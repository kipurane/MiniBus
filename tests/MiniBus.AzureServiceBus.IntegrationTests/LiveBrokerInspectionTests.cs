using Azure.Messaging.ServiceBus;
using MiniBus.Core.Headers;
using MiniBus.Core.Recoverability;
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

    [LiveServiceBusFact]
    public async Task Resubmit_FailedSubscriptionOnlyDeliversToDedicatedQueue()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var scope = CreateScope("recovery");
        var failed = await scope.CreateTopicSubscriptionAsync(token);
        var healthy = await scope.CreateSubscriptionAsync(failed.Topic, token);
        var retry = await scope.CreateQueueAsync(requiresDuplicateDetection: true, cancellationToken: token);
        await using var producer = scope.Client.CreateSender(failed.Topic);
        await using var first = scope.CreateSubscriptionReceiver(failed);
        await using var second = scope.CreateSubscriptionReceiver(healthy);
        await using var destination = scope.CreateQueueReceiver(retry);
        await producer.SendMessageAsync(new ServiceBusMessage("payload") { MessageId = "original" }, token);
        var good = await LiveServiceBusWait.ReceiveAsync(second, healthy.Subscription, ObservationTimeout, token);
        await second.CompleteMessageAsync(good, token);
        var bad = await LiveServiceBusWait.ReceiveAsync(first, failed.Subscription, ObservationTimeout, token);
        await first.DeadLetterMessageAsync(bad, cancellationToken: token);

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await using var action = new AzureServiceBusDeadLetterRecovery(
                LiveServiceBusTestSettings.GetRequiredConnectionString(),
                new DeadLetterRoute(failed.Subscription, failed.Topic, retry), directory.FullName, () => "test");
            var preview = Assert.IsType<DeadLetterPreview>(await action.PreviewAsync(token));
            await action.ResubmitAsync(preview, "test recovery", true, token);
            var recovered = await LiveServiceBusWait.ReceiveAsync(destination, retry, ObservationTimeout, token);
            Assert.Equal(preview.RecoveryId, recovered.MessageId);
            Assert.Equal("original", recovered.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
            await destination.CompleteMessageAsync(recovered, token);
            Assert.Null(await action.PreviewAsync(token));
            Assert.Null(await second.ReceiveMessageAsync(TimeSpan.FromSeconds(5), token));
        }
        finally
        {
            directory.Delete(true);
        }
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
