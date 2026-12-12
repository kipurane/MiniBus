namespace MiniBus.Tooling.Core;

public sealed record MiniBusDeadLetterMessage(
    string MessageId,
    string? CorrelationId,
    DateTimeOffset EnqueuedUtc,
    long SequenceNumber,
    string? MessageIdentity);
