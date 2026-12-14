namespace MiniBus.Persistence.Sql;

public sealed record SqlMiniBusOutboxHealth(
    long PendingCount,
    TimeSpan? OldestPendingAge,
    long ExpiredClaimCount,
    long RetryCount,
    long QuarantinedCount);

public sealed class SqlMiniBusOutboxHealthReader
{
    private readonly MiniBusSqlPersistenceOptions _options;
    private readonly SqlTableNames _tables;
    private readonly int _leaseSeconds;

    public SqlMiniBusOutboxHealthReader(MiniBusSqlPersistenceOptions options)
    {
        _options = options;
        _tables = new SqlTableNames(options);
        _leaseSeconds = SqlMiniBusOutboxStore.GetClaimLeaseSeconds(options);
    }

    public async Task<SqlMiniBusOutboxHealth> ReadAsync(
        string endpointName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointName);
        if (endpointName.Length > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(endpointName));
        }

        var factory = _options.ConnectionFactory
            ?? throw new InvalidOperationException("Outbox health requires a configured SQL connection factory.");
        await using var connection = factory();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            DECLARE @Now datetime2 = SYSUTCDATETIME();
            SELECT COUNT_BIG(CASE WHEN QuarantinedUtc IS NULL THEN 1 END),
                   DATEDIFF_BIG(second, MIN(CASE WHEN QuarantinedUtc IS NULL THEN CreatedUtc END), @Now),
                   COUNT_BIG(CASE WHEN QuarantinedUtc IS NULL AND ClaimedUtc < DATEADD(second, -@Lease, @Now) THEN 1 END),
                   COUNT_BIG(CASE WHEN QuarantinedUtc IS NULL AND NextAttemptUtc IS NOT NULL AND ClaimedUtc IS NULL THEN 1 END),
                   COUNT_BIG(QuarantinedUtc)
            FROM {_tables.Outbox}
            WHERE EndpointName = @Endpoint AND DispatchedUtc IS NULL;
            """;
        SqlMiniBusOutboxStore.AddParameter(command, "@Endpoint", endpointName);
        SqlMiniBusOutboxStore.AddParameter(command, "@Lease", _leaseSeconds);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new SqlMiniBusOutboxHealth(
            reader.GetInt64(0),
            reader.IsDBNull(1) ? null : TimeSpan.FromSeconds(Math.Max(0, reader.GetInt64(1))),
            reader.GetInt64(2),
            reader.GetInt64(3),
            reader.GetInt64(4));
    }
}
