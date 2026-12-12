using Azure.Messaging.ServiceBus;
using MiniBus.Core.Headers;
using MiniBus.Tooling.AzureServiceBus;
using MiniBus.Tooling.Core;

namespace MiniBus.AzureServiceBus.IntegrationTests;

public sealed class LiveBrokerInspectionTests : LiveServiceBusTestBase
{
    private static readonly TimeSpan ObservationTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollingInterval = TimeSpan.FromMilliseconds(500);

    [LiveServiceBusFact]
    public async Task Inspect_ListsEntitiesAndPeeksQueueAndSubscriptionWithoutSettling()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var cancellationToken = deadline.Token;
        var scope = CreateScope("broker-inspection");
        var queue = await scope.CreateQueueAsync(cancellationToken: cancellationToken);
        var subscription = await scope.CreateTopicSubscriptionAsync(cancellationToken);
        var inventory = new AzureServiceBusInventoryReader(LiveServiceBusTestSettings.GetRequiredConnectionString());
        await using var peek = new AzureServiceBusDeadLetterReader(scope.Client);

        Assert.Contains(await inventory.ListTopicsAsync(cancellationToken), entity => entity.Name == subscription.Topic);

        await using var queueReceiver = scope.CreateQueueReceiver(queue);
        await using var subscriptionReceiver = scope.CreateSubscriptionReceiver(subscription);
        await SeedAsync(scope.Client, queue, queueReceiver, cancellationToken);
        await SeedAsync(scope.Client, subscription.Topic, subscriptionReceiver, cancellationToken);

        await AssertCountsAsync(inventory.ListQueuesAsync, queue, cancellationToken);
        await AssertCountsAsync(token => inventory.ListSubscriptionsAsync(subscription.Topic, token),
            subscription.Subscription, cancellationToken);

        await AssertRepeatedPeekAsync(peek, queue, topic: null, cancellationToken);
        await AssertRepeatedPeekAsync(peek, subscription.Subscription, subscription.Topic, cancellationToken);
    }

    private static async Task SeedAsync(
        ServiceBusClient client, string sendTarget, ServiceBusReceiver receiver, CancellationToken cancellationToken)
    {
        await using var sender = client.CreateSender(sendTarget);
        foreach (var id in new[] { "dead-letter-1", "dead-letter-2" })
        {
            var message = new ServiceBusMessage("private payload") { MessageId = id, CorrelationId = "inspection" };
            message.ApplicationProperties[MiniBusHeaderNames.MessageType] = "inspection.message";
            await sender.SendMessageAsync(message, cancellationToken);
            var received = await LiveServiceBusWait.ReceiveAsync(receiver, sendTarget, ObservationTimeout, cancellationToken);
            await receiver.DeadLetterMessageAsync(received, cancellationToken: cancellationToken);
        }

        await sender.SendMessageAsync(new ServiceBusMessage("active") { MessageId = "active" }, cancellationToken);
    }

    private static Task<bool> AssertCountsAsync(
        Func<CancellationToken, Task<IReadOnlyList<MiniBusBrokerEntity>>> read,
        string name, CancellationToken cancellationToken) =>
        LiveServiceBusWait.UntilAsync(async token =>
        {
            var entity = (await read(token)).SingleOrDefault(entity => entity.Name == name);
            var matches = entity is { ActiveMessageCount: 1, DeadLetterMessageCount: 2 };
            return (matches, matches, $"active={entity?.ActiveMessageCount}, dead letter={entity?.DeadLetterMessageCount}");
        }, "one active and two dead-lettered messages", name, ObservationTimeout, PollingInterval, cancellationToken);

    private static async Task AssertRepeatedPeekAsync(
        IMiniBusDeadLetterReader reader, string entityName, string? topic, CancellationToken cancellationToken)
    {
        var first = Assert.Single(await reader.PeekAsync(entityName, topic, 1, cancellationToken));
        var repeated = Assert.Single(await reader.PeekAsync(entityName, topic, 1, cancellationToken));

        Assert.Equal("dead-letter-1", first.MessageId);
        Assert.Equal("inspection", first.CorrelationId);
        Assert.Equal("inspection.message", first.MessageIdentity);
        Assert.Equal(first, repeated);
        Assert.Equal(2, (await reader.PeekAsync(entityName, topic, 2, cancellationToken)).Count);
    }
}
