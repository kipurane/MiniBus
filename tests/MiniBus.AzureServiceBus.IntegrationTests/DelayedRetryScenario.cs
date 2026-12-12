using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Serialization;

namespace MiniBus.AzureServiceBus.IntegrationTests;

// Also compiled into the emulator acceptance suite so both brokers exercise the same failure.
internal static class DelayedRetryScenario
{
    public static async Task VerifySubscriberIsolationAsync(
        ServiceBusClient client,
        string topic,
        string healthySubscription,
        string failingSubscription,
        string retryQueue,
        TimeSpan timeout)
    {
        await using var healthy = client.CreateReceiver(topic, healthySubscription);
        await using var failing = client.CreateReceiver(topic, failingSubscription);
        await using var retries = client.CreateReceiver(retryQueue);
        await using var sender = new AzureServiceBusSender(client);
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapEvent<Notification>(topic);
        routes.MapDelayedRetry<Notification>(retryQueue);
        var serializer = new SystemTextJsonMessageSerializer();
        var dispatcher = new AzureServiceBusTransportDispatcher(
            routes, new AzureServiceBusMessageFactory(serializer), sender);
        var handler = new FailOnceHandler();
        var services = new ServiceCollection();
        services.AddSingleton(routes);
        services.AddSingleton<IAzureServiceBusSender>(sender);
        services.AddSingleton<IMessageSerializer>(serializer);
        services.AddSingleton<IHandleMessages<Notification>>(handler);
        services.AddMiniBusAzureFunctions(options =>
        {
            options.EndpointName = failingSubscription;
            options.Recoverability.DelayedRetries.Add(TimeSpan.FromSeconds(1));
        });
        await using var provider = services.BuildServiceProvider();
        var processor = provider.GetRequiredService<MiniBusProcessor>();

        var notification = new Notification(Guid.NewGuid());
        await dispatcher.PublishAsync(notification);

        var success = await ReceiveAsync(healthy, timeout);
        Assert.Equal(notification, serializer.Deserialize(success.Body, typeof(Notification)));
        await healthy.CompleteMessageAsync(success);

        var failure = await ReceiveAsync(failing, timeout);
        Assert.Equal(success.MessageId, failure.MessageId);
        var originalActions = new ReceiverMessageActions(failing);
        await processor.ProcessAsync(failure, originalActions);
        Assert.Equal(1, originalActions.CompletedMessageCount);
        Assert.Equal(1, handler.Attempts);

        var retry = await ReceiveAsync(retries, timeout);
        Assert.NotEqual(failure.MessageId, retry.MessageId);
        Assert.Equal(failure.MessageId, retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
        Assert.Equal("1", retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.DelayedAttempt]);
        var retryActions = new ReceiverMessageActions(retries);
        await processor.ProcessAsync(retry, retryActions);
        Assert.Equal(1, retryActions.CompletedMessageCount);
        Assert.Equal(2, handler.Attempts);
        Assert.Equal(notification, handler.Handled);
        Assert.Null(await healthy.ReceiveMessageAsync(TimeSpan.FromSeconds(3)));
    }

    private static async Task<ServiceBusReceivedMessage> ReceiveAsync(ServiceBusReceiver receiver, TimeSpan timeout)
    {
        return await receiver.ReceiveMessageAsync(timeout)
            ?? throw new TimeoutException($"No message on '{receiver.EntityPath}' within {timeout}.");
    }

    private sealed record Notification(Guid Id) : IEvent;

    private sealed class FailOnceHandler : IHandleMessages<Notification>
    {
        public int Attempts { get; private set; }
        public Notification? Handled { get; private set; }

        public Task Handle(Notification message, MiniBusContext context, CancellationToken cancellationToken)
        {
            if (++Attempts == 1)
            {
                throw new InvalidOperationException("First delivery failed.");
            }

            Handled = message;
            return Task.CompletedTask;
        }
    }
}
