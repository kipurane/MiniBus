using System.Data.Common;
using MiniBus.Core.Persistence;
using static MiniBus.Persistence.Sql.SqlCommandParameters;

namespace MiniBus.Persistence.Sql;

public sealed class SqlMiniBusOutboxStore : ISqlMiniBusOutboxStore, ISqlMiniBusOutboxBatchStore
{
    private const int MaxRetryDoublings = 6;
    private const int MaxInitialDelaySeconds = int.MaxValue >> MaxRetryDoublings;

    private readonly MiniBusSqlPersistenceOptions _options;
    private readonly SqlOutboxOperationSerializer _operationSerializer;
    private readonly SqlTableNames _tableNames;
    private readonly SqlOutboxScope _scope;
    private readonly int _initialRetryDelaySeconds;
    private readonly int _maxAttempts;

    public SqlMiniBusOutboxStore(
        MiniBusSqlPersistenceOptions options,
        SqlOutboxOperationSerializer operationSerializer)
    {
        _options = options;
        _operationSerializer = operationSerializer;
        _tableNames = new SqlTableNames(options);
        _scope = new SqlOutboxScope(options);

        if (options.OutboxInitialRetryDelay <= TimeSpan.Zero ||
            options.OutboxInitialRetryDelay > TimeSpan.FromSeconds(MaxInitialDelaySeconds))
        {
            throw new InvalidOperationException(
                $"OutboxInitialRetryDelay must be positive and at most {MaxInitialDelaySeconds} seconds.");
        }

        if (options.OutboxMaxAttempts <= 0)
        {
            throw new InvalidOperationException("OutboxMaxAttempts must be greater than zero.");
        }

        _initialRetryDelaySeconds = (int)Math.Ceiling(options.OutboxInitialRetryDelay.TotalSeconds);
        _maxAttempts = options.OutboxMaxAttempts;
    }

    public async Task<IReadOnlyList<MiniBusOutboxStoredOperation>> ClaimPendingAsync(
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        var result = await ClaimBatchAsync(batchSize, cancellationToken).ConfigureAwait(false);
        result.ThrowIfAllFailed();
        return result.Operations;
    }

    Task<SqlMiniBusOutboxClaimResult> ISqlMiniBusOutboxBatchStore.ClaimBatchAsync(
        int batchSize,
        CancellationToken cancellationToken) => ClaimBatchAsync(batchSize, cancellationToken);

    private async Task<SqlMiniBusOutboxClaimResult> ClaimBatchAsync(
        int batchSize,
        CancellationToken cancellationToken)
    {
        if (_options.ConnectionFactory is null)
        {
            throw new InvalidOperationException("MiniBus SQL outbox dispatch requires a SQL Server connection string or DbConnection factory.");
        }

        await using var connection = _options.ConnectionFactory();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var endpointFilter = _scope.Bind(command);

        command.CommandText = $"""
            UPDATE pending
                SET ClaimedUtc = SYSUTCDATETIME(),
                    AttemptCount = AttemptCount + 1,
                    LastError = NULL
            OUTPUT
                inserted.Id,
                inserted.OutgoingMessageId,
                inserted.OperationKind,
                inserted.MessageType,
                inserted.Body,
                inserted.HeadersJson,
                inserted.DueTime,
                inserted.AttemptCount
            FROM (
                SELECT TOP (@BatchSize) *
                FROM {_tableNames.Outbox} WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE DispatchedUtc IS NULL
                  AND QuarantinedUtc IS NULL
                  AND (NextAttemptUtc IS NULL OR NextAttemptUtc <= SYSUTCDATETIME())
                  AND (ClaimedUtc IS NULL OR ClaimedUtc < DATEADD(second, -@ClaimLeaseSeconds, SYSUTCDATETIME()))
                  {endpointFilter}
                ORDER BY COALESCE(NextAttemptUtc, CreatedUtc), Id
            ) AS pending;
            """;
        AddParameter(command, "@BatchSize", batchSize);

        var operations = new List<MiniBusOutboxStoredOperation>();
        var failures = new List<(Guid Id, int AttemptCount, Exception Error)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var id = reader.GetGuid(0);
                var attemptCount = reader.GetInt32(7);
                try
                {
                    operations.Add(_operationSerializer.Deserialize(
                        id,
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        (byte[])reader.GetValue(4),
                        reader.GetString(5),
                        reader.IsDBNull(6) ? null : (DateTimeOffset)reader.GetValue(6),
                        attemptCount));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add((id, attemptCount, exception));
                }
            }
        }

        foreach (var failure in failures)
        {
            // Even if another worker has reclaimed this row, decoding failed for this batch.
            await TryMarkFailedAsync(failure.Id, failure.AttemptCount, failure.Error, cancellationToken)
                .ConfigureAwait(false);
        }

        return new SqlMiniBusOutboxClaimResult(
            operations,
            failures.Count,
            failures.Count > 0 ? failures[0].Error : null);
    }

    public Task<SqlCleanupPreview> PreviewCleanupAsync(CancellationToken cancellationToken = default)
        => RunCleanupAsync(preview: true, cancellationToken);

    public async Task<int> CleanupAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunCleanupAsync(preview: false, cancellationToken).ConfigureAwait(false);
        return result.InboxDeletes + result.DispatchedOutboxDeletes;
    }

    public Task<bool> TryMarkDispatchedAsync(
        Guid operationId,
        int attemptCount,
        CancellationToken cancellationToken = default)
    {
        return ExecuteStatusUpdateAsync(
            operationId,
            attemptCount,
            "DispatchedUtc = SYSUTCDATETIME(), ClaimedUtc = NULL, LastError = NULL, NextAttemptUtc = NULL",
            error: null,
            cancellationToken);
    }

    public Task<bool> TryMarkFailedAsync(
        Guid operationId,
        int attemptCount,
        Exception exception,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return ExecuteStatusUpdateAsync(
            operationId,
            attemptCount,
            """
            ClaimedUtc = NULL,
            LastError = @LastError,
            QuarantinedUtc = CASE WHEN AttemptCount >= @MaxAttempts THEN SYSUTCDATETIME() END,
            NextAttemptUtc = CASE WHEN AttemptCount < @MaxAttempts THEN
                DATEADD(second, @InitialDelaySeconds * POWER(2,
                    CASE WHEN AttemptCount > @MaxDoublings THEN @MaxDoublings ELSE AttemptCount - 1 END),
                    SYSUTCDATETIME())
            END
            """,
            _options.RedactOutboxErrors
                ? exception.GetType().FullName ?? exception.GetType().Name
                : exception.ToString(),
            cancellationToken);
    }

    private async Task<bool> ExecuteStatusUpdateAsync(
        Guid operationId,
        int attemptCount,
        string setClause,
        string? error,
        CancellationToken cancellationToken)
    {
        if (_options.ConnectionFactory is null)
        {
            throw new InvalidOperationException("MiniBus SQL outbox dispatch requires a SQL Server connection string or DbConnection factory.");
        }

        await using var connection = _options.ConnectionFactory();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE {_tableNames.Outbox}
            SET {setClause}
            WHERE Id = @Id AND AttemptCount = @AttemptCount AND ClaimedUtc IS NOT NULL
              AND DispatchedUtc IS NULL AND QuarantinedUtc IS NULL;
            SELECT @@ROWCOUNT;
            """;
        AddParameter(command, "@Id", operationId);
        AddParameter(command, "@AttemptCount", attemptCount);

        if (error is not null)
        {
            AddParameter(command, "@LastError", error);
            AddParameter(command, "@MaxAttempts", _maxAttempts);
            AddParameter(command, "@InitialDelaySeconds", _initialRetryDelaySeconds);
            AddParameter(command, "@MaxDoublings", MaxRetryDoublings);
        }

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is 1;
    }

    private async Task<SqlCleanupPreview> RunCleanupAsync(bool preview, CancellationToken cancellationToken)
    {
        if (_options.InboxRetention < TimeSpan.Zero || _options.DispatchedOutboxRetention < TimeSpan.Zero)
        {
            throw new InvalidOperationException("SQL cleanup retention windows cannot be negative.");
        }

        var now = DateTimeOffset.UtcNow;
        var inboxCutoff = now - _options.InboxRetention;
        var dispatchedCutoff = now - _options.DispatchedOutboxRetention;
        var failedCutoff = preview ? now - _options.FailedOutboxRetention : null;
        if (inboxCutoff is null && dispatchedCutoff is null && failedCutoff is null)
        {
            return new(0, 0, 0, 0, 0);
        }

        if (_options.ConnectionFactory is null)
        {
            throw new InvalidOperationException("MiniBus SQL cleanup requires a SQL Server connection string or DbConnection factory.");
        }

        await using var connection = _options.ConnectionFactory();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        AddParameter(command, "@BatchSize", _options.CleanupBatchSize);

        // Each delete commits independently. Only a later pass can release a reservation
        // after every matching outgoing ID has actually been removed.
        var inbox = await CountOrDeleteAsync("i", inboxCutoff, $"""
            FROM {_tableNames.Inbox} AS i
            WHERE i.ProcessedUtc < @CutoffUtc
              AND NOT EXISTS (
                  SELECT 1 FROM {_tableNames.Outbox} AS o
                  WHERE o.EndpointName = i.EndpointName AND o.IncomingMessageId = i.MessageId
                    AND CONVERT(varbinary(400), o.EndpointName) = i.EndpointKey
                    AND CONVERT(varbinary(400), o.IncomingMessageId) = i.MessageKey)
            """).ConfigureAwait(false);
        var dispatched = await CountOrDeleteAsync("o", dispatchedCutoff, $"""
            FROM {_tableNames.Outbox} AS o
            WHERE o.DispatchedUtc < @CutoffUtc
              AND (o.DueTime IS NULL OR o.DueTime < @CutoffUtc)
            """).ConfigureAwait(false);

        if (failedCutoff is null)
        {
            return new(inbox, dispatched, 0, 0, 0);
        }

        // Match the former failed-row DELETE predicate, without limiting exposure to one batch.
        command.CommandText = $"""
            SELECT COUNT_BIG(CASE WHEN QuarantinedUtc IS NULL AND NextAttemptUtc IS NOT NULL THEN 1 END),
                   COUNT_BIG(QuarantinedUtc),
                   COUNT_BIG(CASE WHEN QuarantinedUtc IS NULL AND NextAttemptUtc IS NULL THEN 1 END)
            FROM {_tableNames.Outbox}
            WHERE DispatchedUtc IS NULL AND ClaimedUtc IS NULL
              AND LastError IS NOT NULL AND CreatedUtc < @FailedCutoffUtc;
            """;
        AddParameter(command, "@FailedCutoffUtc", failedCutoff.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new(inbox, dispatched, reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));

        async Task<int> CountOrDeleteAsync(string alias, DateTimeOffset? cutoff, string eligible)
        {
            if (cutoff is null)
            {
                return 0;
            }

            command.CommandText = preview
                ? $"SELECT COUNT(*) FROM (SELECT TOP (@BatchSize) 1 AS Candidate {eligible}) AS candidates;"
                : $"DELETE TOP (@BatchSize) {alias} {eligible}; SELECT @@ROWCOUNT;";
            AddParameter(command, "@CutoffUtc", cutoff.Value);
            var count = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            command.Parameters.RemoveAt("@CutoffUtc");
            return (int)count!;
        }
    }
}
