using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using MiniBus.Core.ClaimCheck;
using MiniBus.Core.Headers;
using MiniBus.Core.Persistence;
using static MiniBus.Persistence.Sql.SqlCommandParameters;

namespace MiniBus.Persistence.Sql;

/// <summary>A stable business request key within the producing endpoint and operation.</summary>
public sealed record SqlProducerKey(string Operation, string Key, TimeSpan Retention);

/// <summary>Only a new enqueue needs the associated business write.</summary>
public sealed record SqlProducerEnqueueResult(string OutgoingMessageId, bool IsDuplicate);

internal sealed record SqlProducerReservation(byte[] ScopeHash, byte[] RequestHash, int Seconds)
{
    internal static SqlProducerReservation Create(
        string outbox, string endpoint, SqlProducerKey key, MiniBusOutboxOperation operation, MiniBusOutgoingMessage frozen)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key.Operation, nameof(key.Operation));
        ArgumentException.ThrowIfNullOrWhiteSpace(key.Key, nameof(key.Key));
        var seconds = Math.Ceiling(key.Retention.TotalSeconds);
        if (seconds is <= 0 or > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(key.Retention));
        }

        var scope = Digest(writer =>
        {
            writer.Write(outbox);
            writer.Write(endpoint);
            writer.Write(key.Operation);
            writer.Write(key.Key);
        });
        var request = Digest(writer =>
        {
            writer.Write(operation.Kind.ToString());
            writer.Write(operation.DueTime?.UtcTicks ?? -1);
            writer.Write(SHA256.HashData(frozen.Body.ToMemory().Span));
            foreach (var (name, value) in frozen.Headers.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (name != MiniBusHeaderNames.MessageId)
                {
                    writer.Write(name);
                    writer.Write(value);
                }
            }
        });
        return new(scope, request, (int)seconds);
    }

    // Length-prefixed strict UTF-8 keeps field boundaries stable and rejects malformed keys.
    private static byte[] Digest(Action<BinaryWriter> write)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, new UTF8Encoding(false, true));
        write(writer);
        return SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    internal async Task<string?> LockAndCheckAsync(
        DbConnection connection, DbTransaction transaction, string table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Hold the existing row or the missing key range until the caller completes the transaction.
        command.CommandText = $"""
            DECLARE @existing nvarchar(200), @request binary(32), @expiry datetime2(7);
            SELECT @existing = OutgoingMessageId, @request = RequestHash, @expiry = ExpiresUtc
            FROM {table} WITH (UPDLOCK, HOLDLOCK)
            WHERE ScopeHash = @ScopeHash;

            IF @expiry <= SYSUTCDATETIME()
                DELETE FROM {table} WHERE ScopeHash = @ScopeHash;
            ELSE IF @existing IS NOT NULL
                SELECT CASE WHEN @request = @RequestHash THEN @existing ELSE N'' END;
            """;
        AddParameter(command, "@ScopeHash", ScopeHash);
        AddParameter(command, "@RequestHash", RequestHash);
        var existing = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return existing is ""
            ? throw new InvalidOperationException("The producer key already identifies a different outgoing operation.")
            : (string?)existing;
    }
}
