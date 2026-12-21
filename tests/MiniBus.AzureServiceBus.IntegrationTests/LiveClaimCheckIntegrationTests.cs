using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.ClaimCheck;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Serialization;

namespace MiniBus.AzureServiceBus.IntegrationTests;

public sealed class LiveClaimCheckIntegrationTests : LiveServiceBusTestBase
{
    [LiveServiceBusFact]
    public async Task DelayedRetry_PreservesClaimCheckReferenceAndRestoresPayloadOnBothDeliveries()
    {
        var scope = CreateScope("claim-check");
        var queue = await scope.CreateQueueAsync();
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var sender = new AzureServiceBusSender(scope.Client);
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<Upload>(queue);
        var serializer = new SystemTextJsonMessageSerializer();
        var store = new PayloadStore();
        var options = new MiniBusClaimCheckOptions { Enabled = true, PayloadThresholdBytes = 1024 };
        var dispatcher = new AzureServiceBusTransportDispatcher(
            routes, new AzureServiceBusMessageFactory(serializer, options, store), sender);
        var handler = new FailOnceHandler();
        var services = new ServiceCollection();
        services.AddSingleton(routes);
        services.AddSingleton<IAzureServiceBusSender>(sender);
        services.AddSingleton<IMessageSerializer>(serializer);
        services.AddSingleton<IMiniBusClaimCheckPayloadStore>(store);
        services.AddSingleton<IHandleMessages<Upload>>(handler);
        services.AddMiniBusAzureFunctions(config =>
        {
            config.EndpointName = "LiveClaimCheck";
            config.Recoverability.DelayedRetries.Add(TimeSpan.FromSeconds(1));
        });
        await using var provider = services.BuildServiceProvider();
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var actions = new ReceiverMessageActions(receiver);
        var command = new Upload(Guid.NewGuid(), new string('x', 8192));
        await dispatcher.SendAsync(command);

        var reference = Assert.Single(store.Writes);
        var envelope = MiniBusClaimCheckEnvelope.FromReference(reference).ToBinaryData();
        string? originalId = null;
        for (var delivery = 1; delivery <= 2; delivery++)
        {
            var message = await LiveServiceBusWait.ReceiveAsync(receiver, queue, TimeSpan.FromSeconds(30));
            var headers = AzureServiceBusHeaderMapper.ReadHeaders(message);
            Assert.True(MiniBusClaimCheckReferenceReader.IsClaimChecked(headers));
            Assert.Equal(reference, MiniBusClaimCheckReferenceReader.Read(headers));
            Assert.Equal(envelope.ToString(), message.Body.ToString());
            if (delivery == 1)
            {
                originalId = message.MessageId;
            }
            else
            {
                Assert.NotEqual(originalId, message.MessageId);
                Assert.Equal(originalId, headers[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
                Assert.Equal("1", headers[MiniBusRecoverabilityHeaderNames.DelayedAttempt]);
            }

            await processor.ProcessAsync(message, actions);
            Assert.Equal(delivery, actions.CompletedMessageCount);
            Assert.Equal(delivery, store.ReadCount);
            Assert.Equal(delivery, handler.Messages.Count);
            Assert.Equal(command, handler.Messages[^1]);
        }

        Assert.Single(store.Writes);
    }

    public sealed record Upload(Guid Id, string Content) : ICommand;

    private sealed class FailOnceHandler : IHandleMessages<Upload>
    {
        public List<Upload> Messages { get; } = [];

        public Task Handle(Upload message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            if (Messages.Count == 1)
            {
                throw new InvalidOperationException("Retry the claim-checked command.");
            }

            return Task.CompletedTask;
        }
    }

    private sealed class PayloadStore : IMiniBusClaimCheckPayloadStore
    {
        private readonly Dictionary<MiniBusClaimCheckPayloadReference, BinaryData> _payloads = new();
        public IEnumerable<MiniBusClaimCheckPayloadReference> Writes => _payloads.Keys;
        public int ReadCount { get; private set; }

        public Task<MiniBusClaimCheckPayloadReference> WriteAsync(BinaryData payload,
            MiniBusClaimCheckPayloadWriteOptions? options = null, CancellationToken cancellationToken = default)
        {
            var id = Guid.NewGuid().ToString("N");
            var reference = new MiniBusClaimCheckPayloadReference(
                MiniBusClaimCheckProviderNames.AzureBlobStorage, "live-payloads", $"{id}.json", id,
                payload.ToMemory().Length, options?.ContentType, DateTimeOffset.UtcNow, null);
            _payloads.Add(reference, payload);
            return Task.FromResult(reference);
        }

        public Task<BinaryData> ReadAsync(MiniBusClaimCheckPayloadReference reference,
            CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return Task.FromResult(_payloads[reference]);
        }
    }
}
