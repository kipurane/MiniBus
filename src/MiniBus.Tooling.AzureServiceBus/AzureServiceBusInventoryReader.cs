using Azure;
using Azure.Messaging.ServiceBus.Administration;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.AzureServiceBus;

public sealed class AzureServiceBusInventoryReader(ServiceBusAdministrationClient client) : IMiniBusBrokerInventoryReader
{
    public AzureServiceBusInventoryReader(string connectionString)
        : this(new ServiceBusAdministrationClient(connectionString))
    {
    }

    public Task<IReadOnlyList<MiniBusBrokerEntity>> ListQueuesAsync(CancellationToken cancellationToken = default) =>
        ReadWithCountsAsync(
            () => client.GetQueuesRuntimePropertiesAsync(cancellationToken),
            queue => new MiniBusBrokerEntity(queue.Name, ActiveMessageCount: queue.ActiveMessageCount,
                DeadLetterMessageCount: queue.DeadLetterMessageCount),
            () => client.GetQueuesAsync(cancellationToken),
            queue => new MiniBusBrokerEntity(queue.Name),
            cancellationToken);

    public Task<IReadOnlyList<MiniBusBrokerEntity>> ListTopicsAsync(CancellationToken cancellationToken = default) =>
        ReadAsync(client.GetTopicsAsync(cancellationToken), topic => new MiniBusBrokerEntity(topic.Name), cancellationToken);

    public Task<IReadOnlyList<MiniBusBrokerEntity>> ListSubscriptionsAsync(
        string topic, CancellationToken cancellationToken = default) =>
        ReadWithCountsAsync(
            () => client.GetSubscriptionsRuntimePropertiesAsync(topic, cancellationToken),
            subscription => new MiniBusBrokerEntity(subscription.SubscriptionName, topic,
                subscription.ActiveMessageCount, subscription.DeadLetterMessageCount),
            () => client.GetSubscriptionsAsync(topic, cancellationToken),
            subscription => new MiniBusBrokerEntity(subscription.SubscriptionName, topic),
            cancellationToken);

    private static async Task<IReadOnlyList<MiniBusBrokerEntity>> ReadWithCountsAsync<TRuntime, TProperties>(
        Func<AsyncPageable<TRuntime>> runtime,
        Func<TRuntime, MiniBusBrokerEntity> mapRuntime,
        Func<AsyncPageable<TProperties>> properties,
        Func<TProperties, MiniBusBrokerEntity> mapProperties,
        CancellationToken cancellationToken)
        where TRuntime : notnull
        where TProperties : notnull
    {
        try
        {
            return await ReadAsync(runtime(), mapRuntime, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (ServiceBusInspectionDiagnostics.IsUnsupported(exception))
        {
            return await ReadAsync(properties(), mapProperties, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<IReadOnlyList<MiniBusBrokerEntity>> ReadAsync<T>(
        AsyncPageable<T> results, Func<T, MiniBusBrokerEntity> map, CancellationToken cancellationToken)
        where T : notnull
    {
        var entities = new List<MiniBusBrokerEntity>();
        await foreach (var result in results.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            entities.Add(map(result));
        }

        return entities;
    }
}
