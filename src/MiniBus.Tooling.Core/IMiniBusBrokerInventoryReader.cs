namespace MiniBus.Tooling.Core;

public interface IMiniBusBrokerInventoryReader
{
    Task<IReadOnlyList<MiniBusBrokerEntity>> ListQueuesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MiniBusBrokerEntity>> ListTopicsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MiniBusBrokerEntity>> ListSubscriptionsAsync(
        string topic, CancellationToken cancellationToken = default);
}
