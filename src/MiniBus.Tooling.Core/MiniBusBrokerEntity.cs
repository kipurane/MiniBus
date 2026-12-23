using System.Collections.ObjectModel;

namespace MiniBus.Tooling.Core;

public sealed class BrokerInventoryPage(IList<MiniBusBrokerEntity> entities, bool isTruncated)
    : ReadOnlyCollection<MiniBusBrokerEntity>(entities)
{
    public const int MaximumEntities = 500;

    public bool IsTruncated { get; } = isTruncated;
}

public sealed record MiniBusBrokerEntity(
    string Name,
    string? Topic = null,
    long? ActiveMessageCount = null,
    long? DeadLetterMessageCount = null);
