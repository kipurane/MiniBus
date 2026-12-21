namespace MiniBus.Tooling.Core;

public sealed record MiniBusOutboxRecord(
    Guid Id,
    string OutgoingMessageId,
    string EndpointName,
    string IncomingMessageId,
    string OperationKind,
    string MessageType,
    DateTimeOffset? DueTime,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? ClaimedUtc,
    DateTimeOffset? DispatchedUtc,
    int AttemptCount,
    string? LastErrorSummary,
    MiniBusOutboxStatus Status,
    IReadOnlyDictionary<string, string> Headers)
{
    public string StatusName => Status.ToString();

    public DateTimeOffset? NextAttemptUtc { get; init; }

    public DateTimeOffset? QuarantinedUtc { get; init; }

    public TimeSpan? ClaimAge { get; init; }

    public bool? ClaimExpired { get; init; }

    public string? CorrelationId { get; init; }
}
