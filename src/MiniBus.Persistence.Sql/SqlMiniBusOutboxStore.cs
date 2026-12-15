using System.Data.Common;
using MiniBus.Core.Persistence;

namespace MiniBus.Persistence.Sql;

public sealed class SqlMiniBusOutboxStore : ISqlMiniBusOutboxStore, ISqlMiniBusOutboxBatchStore
{
    private const int MaxRetryDoublings = 6;
    private const int MaxInitialDelaySeconds = int.MaxValue >> MaxRetryDoublings;

    private readonly MiniBusSqlPersistenceOptions _options;
    private readonly SqlOutboxOperationSerializer _operationSerializer;
    private readonly SqlTableNames _tableNames;
    private readonly string? _dispatcherEndpointName;
    private readonly int _claimLeaseSeconds;
    private readonly int _initialRetryDelaySeconds;
    private readonly int _maxAttempts;

    public SqlMiniBusOutboxStore(
        MiniBusSqlPersistenceOptions options,
        SqlOutboxOperationSerializer operationSerializer)
    {
        _options = options;
        _operationSerializer = operationSerializer;
        _tableNames = new SqlTableNames(options);
        _claimLeaseSeconds = GetClaimLeaseSeconds(options);

        _dispatcherEndpointName = options.DispatcherEndpointName;
        if (_dispatcherEndpointName is not null &&
            (string.IsNullOrWhiteSpace(_dispatcherEndpointName) || _dispatcherEndpointName.Length > 200))
        {
            throw new InvalidOperationException("DispatcherEndpointName must be nonblank and fit in nvarchar(200).");
        }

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
        var endpointFilter = string.Empty;
        if (_dispatcherEndpointName is not null)
        {
            // SQL equality pads trailing spaces even with a binary collation.
            endpointFilter = """
                AND EndpointName COLLATE Latin1_General_100_BIN2 = @EndpointName
                AND DATALENGTH(EndpointName) = DATALENGTH(@EndpointName)
                """;
            AddParameter(command, "@EndpointName", _dispatcherEndpointName);
        }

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
        AddParameter(command, "@ClaimLeaseSeconds", _claimLeaseSeconds);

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

    public async Task<int> CleanupAsync(CancellationToken cancellationToken = default)
    {
        var deleted = 0;

        if (_options.InboxRetention is not null)
        {
            deleted += await ExecuteCleanupAsync(
                    $"""
                    DELETE TOP (@BatchSize)
                    FROM {_tableNames.Inbox}
                    WHERE ProcessedUtc < @CutoffUtc;
                    """,
                    DateTimeOffset.UtcNow.Subtract(_options.InboxRetention.Value),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (_options.DispatchedOutboxRetention is not null)
        {
            deleted += await ExecuteCleanupAsync(
                    $"""
                    DELETE TOP (@BatchSize)
                    FROM {_tableNames.Outbox}
                    WHERE DispatchedUtc IS NOT NULL
                      AND DispatchedUtc < @CutoffUtc;
                    """,
                    DateTimeOffset.UtcNow.Subtract(_options.DispatchedOutboxRetention.Value),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (_options.FailedOutboxRetention is not null)
        {
            deleted += await ExecuteCleanupAsync(
                    $"""
                    DELETE TOP (@BatchSize)
                    FROM {_tableNames.Outbox}
                    WHERE DispatchedUtc IS NULL
                      AND ClaimedUtc IS NULL
                      AND LastError IS NOT NULL
                      AND CreatedUtc < @CutoffUtc;
                    """,
                    DateTimeOffset.UtcNow.Subtract(_options.FailedOutboxRetention.Value),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return deleted;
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

    private async Task<int> ExecuteCleanupAsync(
        string commandText,
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken)
    {
        if (_options.ConnectionFactory is null)
        {
            throw new InvalidOperationException("MiniBus SQL cleanup requires a SQL Server connection string or DbConnection factory.");
        }

        await using var connection = _options.ConnectionFactory();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = commandText;
        AddParameter(command, "@BatchSize", _options.CleanupBatchSize);
        AddParameter(command, "@CutoffUtc", cutoffUtc);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static int GetClaimLeaseSeconds(MiniBusSqlPersistenceOptions options)
    {
        if (options.OutboxClaimLeaseDuration <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("MiniBus SQL outbox claim lease duration must be greater than zero.");
        }

        return (int)Math.Ceiling(options.OutboxClaimLeaseDuration.TotalSeconds);
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
