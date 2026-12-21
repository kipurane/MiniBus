using Azure.Messaging.ServiceBus;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Contracts;
using MiniBus.Core.Persistence;
using MiniBus.Core.Serialization;
using HeaderNames = MiniBus.Core.Headers.MiniBusHeaderNames;

namespace MiniBus.AzureServiceBus.IntegrationTests;

public sealed class LiveOutboxReplayIntegrationTests : LiveServiceBusTestBase
{
    [LiveServiceBusFact]
    public Task ReplayedStoredOperation_UsesDeterministicMessageIdAndBrokerSuppressesDuplicate() =>
        VerifyReplayAsync(MiniBusOutboxOperationKind.Send);

    [LiveServiceBusFact]
    public Task ReplayedScheduledOperation_DeliversOnceWhenDue() =>
        VerifyReplayAsync(MiniBusOutboxOperationKind.Schedule);

    private async Task VerifyReplayAsync(MiniBusOutboxOperationKind kind)
    {
        var scheduled = kind == MiniBusOutboxOperationKind.Schedule;
        var scope = CreateScope(scheduled ? "scheduled-replay" : "outbox-replay");
        var queue = await scope.CreateQueueAsync(requiresDuplicateDetection: true);
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var azureSender = new AzureServiceBusSender(scope.Client);
        var recordingSender = new RecordingForwardingSender(azureSender);
        var serializer = new SystemTextJsonMessageSerializer();
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<ReplayCommand>(queue);
        var dispatcher = new AzureServiceBusTransportDispatcher(
            routes,
            new AzureServiceBusMessageFactory(serializer),
            recordingSender);
        var command = new ReplayCommand(Guid.NewGuid());
        var outgoingMessageId = $"outbox-{Guid.NewGuid():N}";
        var operation = new MiniBusOutboxStoredOperation(
            Guid.NewGuid(),
            outgoingMessageId,
            kind,
            serializer.Serialize(command, typeof(ReplayCommand)),
            typeof(ReplayCommand),
            new Dictionary<string, string>
            {
                [HeaderNames.CorrelationId] = $"correlation-{Guid.NewGuid():N}"
            },
            DueTime: scheduled ? DateTimeOffset.UtcNow.AddSeconds(8) : null,
            AttemptCount: 1);

        await dispatcher.DispatchAsync(operation);
        Assert.Equal(outgoingMessageId, Assert.Single(recordingSender.MessageIds));
        await dispatcher.DispatchAsync(operation with { AttemptCount = 2 });

        Assert.Equal(scheduled ? 2 : 0, recordingSender.ScheduleCount);
        Assert.Equal(2, recordingSender.MessageIds.Count);
        Assert.All(recordingSender.MessageIds, messageId => Assert.Equal(outgoingMessageId, messageId));

        var received = await LiveServiceBusWait.ReceiveAsync(receiver, queue, TimeSpan.FromSeconds(30));
        try
        {
            Assert.Equal(outgoingMessageId, received.MessageId);
            Assert.Equal(command, serializer.Deserialize(received.Body, typeof(ReplayCommand)));
            if (operation.DueTime is { } due)
            {
                Assert.True(received.EnqueuedTime >= due.AddSeconds(-2),
                    $"Replay arrived at {received.EnqueuedTime:O} before the permitted window for {due:O}.");
            }
        }
        finally
        {
            await receiver.CompleteMessageAsync(received);
        }

        var duplicate = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(5));
        Assert.Null(duplicate);
    }

    public sealed record ReplayCommand(Guid Id) : ICommand;
}
