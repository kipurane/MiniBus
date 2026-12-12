namespace MiniBus.Tooling.Core;

public sealed record MiniBusBrokerEntity(
    string Name,
    string? Topic = null,
    long? ActiveMessageCount = null,
    long? DeadLetterMessageCount = null);
