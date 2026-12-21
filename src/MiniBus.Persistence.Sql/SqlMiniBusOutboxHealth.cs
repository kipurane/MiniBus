using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MiniBus.Persistence.Sql;

/// <summary>Samples the configured SQL dispatcher scope independently of delivery.</summary>
public sealed class SqlMiniBusOutboxHealth
{
    private const string Prefix = "minibus.sql_outbox.";
    private static readonly Meter Meter = SqlMiniBusOutboxMetrics.Meter;
    private static readonly Gauge<long> Backlog = Meter.CreateGauge<long>(
        Prefix + "backlog", "{operation}", "Undispatched operations outside quarantine.");
    private static readonly Gauge<long> Expired = Meter.CreateGauge<long>(
        Prefix + "expired_claims", "{operation}", "Active operations with expired claims.");
    private static readonly Gauge<long> Retries = Meter.CreateGauge<long>(
        Prefix + "retries", "{operation}", "Active operations with retry timestamps.");
    private static readonly Gauge<long> Quarantine = Meter.CreateGauge<long>(
        Prefix + "quarantined", "{operation}", "Undispatched operations in quarantine.");
    private static readonly Gauge<long> Oldest = Meter.CreateGauge<long>(
        Prefix + "oldest_eligible_age", "s", "Seconds since the oldest eligible operation became eligible.");
    private static readonly Gauge<long> LastDispatch = Meter.CreateGauge<long>(
        Prefix + "last_dispatch_time", "s", "Latest retained dispatch in Unix seconds or zero if unknown.");
    private static readonly Gauge<long> Sample = Meter.CreateGauge<long>(
        Prefix + "sample_time", "s", "SQL observation time in Unix seconds.");

    private readonly MiniBusSqlPersistenceOptions _options;
    private readonly SqlTableNames _tables;
    private readonly SqlOutboxScope _scope;

    public SqlMiniBusOutboxHealth(MiniBusSqlPersistenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _tables = new SqlTableNames(options);
        _scope = new SqlOutboxScope(options);
    }

    /// <summary>Publish one observation when listening. Database failures propagate to the scheduler.</summary>
    public async Task SampleAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Backlog.Enabled && !Expired.Enabled && !Retries.Enabled && !Quarantine.Enabled &&
            !Oldest.Enabled && !LastDispatch.Enabled && !Sample.Enabled)
        {
            return;
        }

        var factory = _options.ConnectionFactory ??
            throw new InvalidOperationException("Outbox health requires a SQL connection factory.");
        await using var connection = factory();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var filter = _scope.Bind(command);
        command.CommandText = $"""
            DECLARE @now datetimeoffset = SYSUTCDATETIME();
            DECLARE @epoch datetimeoffset = '1970-01-01T00:00:00+00:00';
            WITH work AS (
                SELECT DispatchedUtc, QuarantinedUtc, ClaimedUtc, NextAttemptUtc,
                    CASE WHEN DispatchedUtc IS NULL AND QuarantinedUtc IS NULL THEN 1 ELSE 0 END AS active,
                    DATEADD(second, @ClaimLeaseSeconds, ClaimedUtc) AS leaseEnd,
                    COALESCE(NextAttemptUtc, CreatedUtc) AS ready
                FROM {_tables.Outbox}
                WHERE 1 = 1 {filter}
            )
            SELECT COUNT_BIG(CASE WHEN active = 1 THEN 1 END),
                   COUNT_BIG(CASE WHEN active = 1 AND leaseEnd < @now THEN 1 END),
                   COUNT_BIG(CASE WHEN active = 1 AND NextAttemptUtc IS NOT NULL THEN 1 END),
                   COUNT_BIG(CASE WHEN DispatchedUtc IS NULL AND QuarantinedUtc IS NOT NULL THEN 1 END),
                   COALESCE(DATEDIFF_BIG(second, MIN(CASE WHEN active = 1 AND ready <= @now
                       AND (ClaimedUtc IS NULL OR leaseEnd < @now)
                       THEN CASE WHEN leaseEnd > ready THEN leaseEnd ELSE ready END END), @now), 0),
                   COALESCE(DATEDIFF_BIG(second, @epoch, MAX(DispatchedUtc)), 0),
                   DATEDIFF_BIG(second, @epoch, @now)
            FROM work;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Missing SQL outbox health aggregate.");
        }

        var tags = new TagList();
        if (_scope.Endpoint is not null)
        {
            tags.Add("minibus.endpoint", _scope.Endpoint);
        }

        Backlog.Record(reader.GetInt64(0), tags);
        Expired.Record(reader.GetInt64(1), tags);
        Retries.Record(reader.GetInt64(2), tags);
        Quarantine.Record(reader.GetInt64(3), tags);
        Oldest.Record(reader.GetInt64(4), tags);
        LastDispatch.Record(reader.GetInt64(5), tags);
        Sample.Record(reader.GetInt64(6), tags);
    }
}
