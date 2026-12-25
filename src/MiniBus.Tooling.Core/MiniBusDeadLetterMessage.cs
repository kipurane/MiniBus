using System.Text.Json.Serialization;

namespace MiniBus.Tooling.Core;

public sealed record MiniBusDeadLetterMessage(
    string MessageId,
    string? CorrelationId,
    DateTimeOffset EnqueuedUtc,
    long SequenceNumber,
    string? MessageIdentity)
{
    // Grouping metadata is excluded from the existing CLI and web peek contracts.
    [JsonIgnore]
    public DeadLetterCategory Category { get; init; }

    [JsonIgnore]
    public int? DeliveryCount { get; init; }

    [JsonIgnore]
    public string? TraceId { get; init; }
}

public enum DeadLetterCategory
{
    Unknown,
    Other,
    RetriesExhausted,
    PermanentFailure,
    ProcessingFailed,
    MaxDeliveryCountExceeded,
    Expired,
    HeaderSizeExceeded,
    MaxTransferHopCountExceeded
}
