using System.Data;
using System.Data.Common;
using MiniBus.Core.Headers;
using MiniBus.Core.Persistence;
using MiniBus.Core.Recoverability;
using static MiniBus.Persistence.Sql.SqlCommandParameters;

namespace MiniBus.Persistence.Sql;

/// <summary>Enqueues outgoing messages in an application-owned transaction without an inbox delivery.</summary>
public sealed class SqlMiniBusOutboxWriter
{
    private readonly SqlTableNames _tableNames;
    private readonly SqlOutboxOperationSerializer _serializer;

    public SqlMiniBusOutboxWriter(MiniBusSqlPersistenceOptions options, SqlOutboxOperationSerializer serializer)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(serializer);
        _tableNames = new SqlTableNames(options);
        _serializer = serializer;
    }

    /// <summary>
    /// Inserts one operation and returns its stable dispatch ID. The caller must commit or roll back
    /// the transaction and dispose it. Each call creates a new operation.
    /// </summary>
    public async Task<string> EnqueueAsync(
        DbTransaction transaction,
        string endpointName,
        MiniBusOutboxOperation operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endpointName.Length, 200, nameof(endpointName));
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        if (transaction.Connection is not { State: ConnectionState.Open } connection)
        {
            throw new InvalidOperationException("Enqueue requires an active transaction on an open connection.");
        }

        if (!Enum.IsDefined(operation.Kind) ||
            (operation.Kind == MiniBusOutboxOperationKind.Schedule) != operation.DueTime.HasValue)
        {
            throw new ArgumentException("Specify send, publish or schedule with a due time only for schedule.", nameof(operation));
        }

        if (operation.Headers.Keys.Any(name => name == MiniBusRecoverabilityHeaderNames.OriginalMessageId
            || name.StartsWith("MiniBus.ClaimCheck.", StringComparison.Ordinal)
            || name.StartsWith("MiniBus.Retry.", StringComparison.Ordinal)
            || name.StartsWith("MiniBus.Exception.", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Producer headers cannot include delivery or claim-check metadata.", nameof(operation));
        }

        var id = $"producer:{Guid.NewGuid():N}";
        var headers = new Dictionary<string, string>(operation.Headers, StringComparer.Ordinal)
        {
            [MiniBusHeaderNames.MessageId] = id
        };
        var serialized = await _serializer.SerializeAsync(operation with { Headers = headers }, cancellationToken)
            .ConfigureAwait(false);
        // IncomingMessageId is required by the existing schema. This marker has no inbox counterpart.
        await InsertAsync(connection, transaction, _tableNames, endpointName, id, id, serialized, cancellationToken)
            .ConfigureAwait(false);
        return id;
    }

    internal static async Task InsertAsync(
        DbConnection connection,
        DbTransaction transaction,
        SqlTableNames tableNames,
        string endpointName,
        string sourceId,
        string outgoingMessageId,
        SerializedOutboxOperation serialized,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO {tableNames.Outbox}
                (Id, OutgoingMessageId, EndpointName, IncomingMessageId, OperationKind, MessageType, Body, HeadersJson, CorrelationId, DueTime, CreatedUtc)
            VALUES
                (@Id, @OutgoingMessageId, @EndpointName, @IncomingMessageId, @OperationKind, @MessageType, @Body, @HeadersJson, @CorrelationId, @DueTime, @CreatedUtc);
            """;
        AddParameter(command, "@Id", Guid.NewGuid());
        AddParameter(command, "@OutgoingMessageId", outgoingMessageId);
        AddParameter(command, "@EndpointName", endpointName);
        AddParameter(command, "@IncomingMessageId", sourceId);
        AddParameter(command, "@OperationKind", serialized.OperationKind);
        AddParameter(command, "@MessageType", serialized.MessageType);
        AddParameter(command, "@Body", serialized.Body);
        AddParameter(command, "@HeadersJson", serialized.HeadersJson);
        AddParameter(command, "@CorrelationId", ExtractCorrelationId(serialized.HeadersJson) is { } correlationId
            ? correlationId
            : DBNull.Value);
        AddParameter(command, "@DueTime", serialized.DueTime is null ? DBNull.Value : serialized.DueTime.Value);
        AddParameter(command, "@CreatedUtc", DateTimeOffset.UtcNow);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string? ExtractCorrelationId(string headersJson)
    {
        return SqlOutboxOperationSerializer.DeserializeHeaders(headersJson)
            .TryGetValue(MiniBusHeaderNames.CorrelationId, out var correlationId)
            ? correlationId
            : null;
    }
}
