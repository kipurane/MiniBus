using System.Xml.Linq;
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
            return await ReadAsync(runtime(), mapRuntime, cancellationToken, checkCounts: true).ConfigureAwait(false);
        }
        catch (Exception exception) when (ServiceBusInspectionDiagnostics.IsUnsupported(exception))
        {
            return await ReadAsync(properties(), mapProperties, cancellationToken).ConfigureAwait(false);
        }
    }

    // The SDK defaults omitted counts to zero. Check the same buffered Atom page
    // by entity name, keeping the SDK responsible for parsing the numeric values.
    private static Dictionary<string, (bool Active, bool DeadLetter)>? ReadCountPresence(Response? response)
    {
        if (response is null)
        {
            // Custom clients can supply typed pages without an HTTP response.
            return null;
        }

        XNamespace atom = "http://www.w3.org/2005/Atom";
        var feed = XElement.Parse(response.Content.ToString());
        var counts = new Dictionary<string, (bool, bool)>(StringComparer.Ordinal);
        foreach (var entry in feed.Elements(atom + "entry"))
        {
            var name = entry.Element(atom + "title")?.Value;
            var description = entry.Element(atom + "content")?.Elements().FirstOrDefault();
            var details = description?.Elements().FirstOrDefault(element => element.Name.LocalName == "CountDetails");
            if (name is not null && details is not null)
            {
                counts[name] = (details.Elements().Any(field => field.Name.LocalName == "ActiveMessageCount"),
                    details.Elements().Any(field => field.Name.LocalName == "DeadLetterMessageCount"));
            }
        }

        return counts;
    }

    private static async Task<IReadOnlyList<MiniBusBrokerEntity>> ReadAsync<T>(
        AsyncPageable<T> results, Func<T, MiniBusBrokerEntity> map, CancellationToken cancellationToken,
        bool checkCounts = false)
        where T : notnull
    {
        const int maximumPages = 10;
        var entities = new List<MiniBusBrokerEntity>();
        var pages = 0;
        await foreach (var page in results.AsPages().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            var counts = checkCounts ? ReadCountPresence(page.GetRawResponse()) : null;
            foreach (var item in page.Values)
            {
                if (entities.Count == BrokerInventoryPage.MaximumEntities)
                    return new BrokerInventoryPage(entities, true);

                var entity = map(item);
                if (counts is not null)
                {
                    counts.TryGetValue(entity.Name, out var fields);
                    entity = entity with
                    {
                        ActiveMessageCount = fields.Active ? entity.ActiveMessageCount : null,
                        DeadLetterMessageCount = fields.DeadLetter ? entity.DeadLetterMessageCount : null
                    };
                }

                entities.Add(entity);
            }

            if (++pages == maximumPages || entities.Count == BrokerInventoryPage.MaximumEntities)
                return new BrokerInventoryPage(entities, !string.IsNullOrEmpty(page.ContinuationToken));
        }

        return new BrokerInventoryPage(entities, false);
    }
}
