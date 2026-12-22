namespace MiniBus.Persistence.Sql;

/// <summary>One batch of eligible deletes and all failures exposed by legacy age-based cleanup.</summary>
public sealed record SqlCleanupPreview(
    int InboxDeletes,
    int DispatchedOutboxDeletes,
    long RetriesAtRisk,
    long QuarantinedAtRisk,
    long OtherFailuresAtRisk);
