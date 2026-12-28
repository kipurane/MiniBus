using System.Data.Common;

namespace MiniBus.Persistence.Sql;

public sealed class MiniBusSqlPersistenceOptions
{
    public string ConnectionString { get; set; } = string.Empty;

    public Func<DbConnection>? ConnectionFactory { get; set; }

    public string SchemaName { get; set; } = "MiniBus";

    public string InboxTableName { get; set; } = "Inbox";

    public string OutboxTableName { get; set; } = "Outbox";

    public string SagaTableName { get; set; } = "Sagas";

    /// <summary>Claim only rows written by this endpoint. Null allows all endpoints.</summary>
    public string? DispatcherEndpointName { get; set; }

    public int DispatcherBatchSize { get; set; } = 100;

    /// <summary>Maximum concurrent sends including status updates per claim. Values above one require thread-safe dependencies.</summary>
    public int DispatcherMaxConcurrency { get; set; } = 1;

    public TimeSpan OutboxClaimLeaseDuration { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan OutboxInitialRetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    public int OutboxMaxAttempts { get; set; } = 10;

    public bool RedactOutboxErrors { get; set; } = true;

    public TimeSpan? InboxRetention { get; set; }

    public TimeSpan? DispatchedOutboxRetention { get; set; }

    /// <summary>Preview legacy failure exposure only. Cleanup preserves all undispatched operations.</summary>
    public TimeSpan? FailedOutboxRetention { get; set; }

    public int CleanupBatchSize { get; set; } = 1000;
}
