using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
using HeaderNames = MiniBus.Core.Headers.MiniBusHeaderNames;

namespace MiniBus.AzureServiceBus.IntegrationTests;

public sealed class LiveProcessingIntegrationTests : LiveServiceBusTestBase
{
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(30);

    [LiveServiceBusFact]
    public async Task SuccessfulProcessing_CompletesLiveMessage()
    {
        var scope = CreateScope("processing-complete");
        var queue = await scope.CreateQueueAsync();
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var transportSender = new AzureServiceBusSender(scope.Client);
        var serializer = new SystemTextJsonMessageSerializer();
        var handler = new SuccessfulHandler();
        await using var provider = BuildProvider(serializer, transportSender, handler, immediateRetries: 0);
        await SendInputAsync(scope.Client, queue, serializer, new SuccessfulCommand(Guid.NewGuid()));
        var received = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);

        var actions = new ReceiverMessageActions(receiver);
        await provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(received, actions);

        Assert.Equal(1, handler.InvocationCount);
        Assert.Equal(1, actions.CompletedMessageCount);
        Assert.Null(await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(3)));
    }

    [LiveServiceBusFact]
    public async Task AbandonedMessage_IsRedeliveredAndThenCompletedByMiniBus()
    {
        var scope = CreateScope("processing-abandon");
        var queue = await scope.CreateQueueAsync();
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var transportSender = new AzureServiceBusSender(scope.Client);
        var serializer = new SystemTextJsonMessageSerializer();
        var handler = new SuccessfulHandler();
        await using var provider = BuildProvider(serializer, transportSender, handler, immediateRetries: 0);
        await SendInputAsync(scope.Client, queue, serializer, new SuccessfulCommand(Guid.NewGuid()));
        var firstDelivery = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);
        var actions = new ReceiverMessageActions(receiver);

        await actions.AbandonMessageAsync(firstDelivery);

        var redelivered = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);
        Assert.True(redelivered.DeliveryCount > firstDelivery.DeliveryCount);

        await provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(redelivered, actions);

        Assert.Equal(1, handler.InvocationCount);
        Assert.Equal(1, actions.CompletedMessageCount);
        Assert.Null(await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(3)));
    }

    [LiveServiceBusFact]
    public async Task ImmediateRetry_SucceedsAndCompletesWithoutDeadLettering()
    {
        var scope = CreateScope("processing-retry");
        var queue = await scope.CreateQueueAsync();
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var deadLetterReceiver = scope.CreateDeadLetterReceiver(queue);
        await using var transportSender = new AzureServiceBusSender(scope.Client);
        var serializer = new SystemTextJsonMessageSerializer();
        var handler = new FailOnceHandler();
        await using var provider = BuildProvider(serializer, transportSender, handler, immediateRetries: 1);
        await SendInputAsync(scope.Client, queue, serializer, new RetryCommand(Guid.NewGuid()));
        var received = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);

        var actions = new ReceiverMessageActions(receiver);
        await provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(received, actions);

        Assert.Equal(2, handler.InvocationCount);
        Assert.Equal(1, actions.CompletedMessageCount);
        Assert.Null(await deadLetterReceiver.ReceiveMessageAsync(TimeSpan.FromSeconds(3)));
    }

    [LiveServiceBusFact]
    public async Task ExhaustedRetries_DeadLetterWithMiniBusDiagnostics()
    {
        var scope = CreateScope("processing-deadletter");
        var queue = await scope.CreateQueueAsync();
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var deadLetterReceiver = scope.CreateDeadLetterReceiver(queue);
        await using var transportSender = new AzureServiceBusSender(scope.Client);
        var serializer = new SystemTextJsonMessageSerializer();
        var handler = new PermanentlyFailingHandler();
        await using var provider = BuildProvider(serializer, transportSender, handler, immediateRetries: 1);
        await SendInputAsync(scope.Client, queue, serializer, new FailingCommand(Guid.NewGuid()));
        var received = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);

        await provider.GetRequiredService<MiniBusProcessor>()
            .ProcessAsync(received, new ReceiverMessageActions(receiver));

        Assert.Equal(2, handler.InvocationCount);
        var deadLettered = await LiveServiceBusWait.ReceiveAsync(
            deadLetterReceiver,
            $"{queue}/$deadletterqueue",
            ReceiveTimeout);
        try
        {
            Assert.Equal(
                RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason,
                deadLettered.DeadLetterReason);
            Assert.Contains("permanent live failure", deadLettered.DeadLetterErrorDescription);
            Assert.DoesNotContain("SharedAccessKey", deadLettered.DeadLetterErrorDescription);
        }
        finally
        {
            await deadLetterReceiver.CompleteMessageAsync(deadLettered);
        }
    }

    [LiveServiceBusFact]
    public async Task ExpiredLock_PropagatesCompletionFailureWithoutRetryingSuccessfulHandler()
    {
        var scope = CreateScope("processing-lock-expiry");
        var queue = await scope.CreateQueueAsync(lockDuration: TimeSpan.FromSeconds(10));
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var secondReceiver = scope.CreateQueueReceiver(queue);
        await using var sender = new AzureServiceBusSender(scope.Client);
        var recordingSender = new RecordingForwardingSender(sender);
        var serializer = new SystemTextJsonMessageSerializer();

        // Wait for broker redelivery inside the handler so completion uses the expired lock.
        ServiceBusReceivedMessage? redelivery = null;
        var handler = new SuccessfulHandler(async token =>
        {
            redelivery = await LiveServiceBusWait.ReceiveAsync(secondReceiver, queue, ReceiveTimeout, token);
        });
        await using var provider = BuildProvider(
            serializer, recordingSender, handler, immediateRetries: 1, retryQueue: queue, delayedRetries: 1);
        await SendInputAsync(scope.Client, queue, serializer, new SuccessfulCommand(Guid.NewGuid()));
        var original = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);
        var actions = new ReceiverMessageActions(receiver);

        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var error = await Assert.ThrowsAsync<ServiceBusException>(() => processor.ProcessAsync(original, actions));

        Assert.Equal(ServiceBusFailureReason.MessageLockLost, error.Reason);
        Assert.Equal(1, handler.InvocationCount);
        Assert.Equal(0, actions.CompletedMessageCount);
        Assert.Empty(recordingSender.MessageIds);
        Assert.NotNull(redelivery);
        Assert.Equal(original.MessageId, redelivery.MessageId);
        Assert.Equal(original.SequenceNumber, redelivery.SequenceNumber);
        Assert.True(redelivery.DeliveryCount > original.DeliveryCount);
        await secondReceiver.CompleteMessageAsync(redelivery);
    }

    [LiveServiceBusFact]
    public async Task ExhaustedDelayedRetries_PreserveOriginalIdentityAndDeadLetterFinalAttempt()
    {
        var scope = CreateScope("processing-delayed-exhaustion");
        var queue = await scope.CreateQueueAsync(requiresDuplicateDetection: true);
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var deadLetters = scope.CreateDeadLetterReceiver(queue);
        await using var sender = new AzureServiceBusSender(scope.Client);
        var recordingSender = new RecordingForwardingSender(sender);
        var serializer = new SystemTextJsonMessageSerializer();
        var handler = new PermanentlyFailingHandler();
        await using var provider = BuildProvider(
            serializer, recordingSender, handler, immediateRetries: 0, retryQueue: queue, delayedRetries: 2);
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var actions = new ReceiverMessageActions(receiver);
        var command = new FailingCommand(Guid.NewGuid());
        await SendInputAsync(scope.Client, queue, serializer, command);
        var current = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);
        var originalId = current.MessageId;
        var seenIds = new HashSet<string> { originalId };

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            await processor.ProcessAsync(current, actions);
            Assert.Equal(attempt, handler.InvocationCount);
            Assert.Equal(attempt, actions.CompletedMessageCount);
            Assert.Equal(attempt, recordingSender.ScheduleCount);

            current = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);
            Assert.Equal(recordingSender.MessageIds[^1], current.MessageId);
            Assert.True(seenIds.Add(current.MessageId));
            Assert.Equal(current.MessageId, current.ApplicationProperties[HeaderNames.MessageId]);
            Assert.Equal(originalId, current.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
            Assert.Equal(attempt.ToString(System.Globalization.CultureInfo.InvariantCulture),
                current.ApplicationProperties[MiniBusRecoverabilityHeaderNames.DelayedAttempt]);
            Assert.Equal(command, serializer.Deserialize(current.Body, typeof(FailingCommand)));
        }

        await processor.ProcessAsync(current, actions);
        Assert.Equal(3, handler.InvocationCount);
        Assert.Equal(2, actions.CompletedMessageCount);
        Assert.Equal(2, recordingSender.MessageIds.Count);

        var failed = await LiveServiceBusWait.ReceiveAsync(deadLetters, $"{queue}/$deadletterqueue", ReceiveTimeout);
        Assert.Equal(current.MessageId, failed.MessageId);
        Assert.Equal(RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason, failed.DeadLetterReason);
        Assert.Contains("permanent live failure", failed.DeadLetterErrorDescription);
        Assert.Contains("DelayedAttempt=2", failed.DeadLetterErrorDescription);
        Assert.Contains("MaxDelayedAttempts=2", failed.DeadLetterErrorDescription);
        Assert.Contains($"OriginalMessageId={originalId}", failed.DeadLetterErrorDescription);
        await deadLetters.CompleteMessageAsync(failed);
        Assert.Null(await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(3)));
    }

    [LiveServiceBusFact]
    public async Task MalformedInputs_DeadLetterWithRedactedDiagnosticsWithoutInvokingHandler()
    {
        var scope = CreateScope("malformed-inputs");
        var queue = await scope.CreateQueueAsync();
        await using var receiver = scope.CreateQueueReceiver(queue);
        await using var deadLetters = scope.CreateDeadLetterReceiver(queue);
        await using var sender = scope.Client.CreateSender(queue);
        await using var transport = new AzureServiceBusSender(scope.Client);
        var serializer = new SystemTextJsonMessageSerializer();
        var handler = new SuccessfulHandler();
        await using var provider = BuildProvider(serializer, transport, handler, immediateRetries: 0, redact: true);
        var processor = provider.GetRequiredService<MiniBusProcessor>();

        await VerifyAsync(BinaryData.FromString("{"), typeof(SuccessfulCommand).AssemblyQualifiedName!,
            RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason, typeof(System.Text.Json.JsonException));
        await VerifyAsync(serializer.Serialize(new SuccessfulCommand(Guid.NewGuid()), typeof(SuccessfulCommand)),
            "unknown.live.contract", RecoverabilityDecisionMaker.PermanentFailureDeadLetterReason,
            typeof(MiniBusMessageTypeResolutionException));

        async Task VerifyAsync(BinaryData body, string identity, string reason, Type error)
        {
            var input = new ServiceBusMessage(body) { MessageId = Guid.NewGuid().ToString("N") };
            input.ApplicationProperties[HeaderNames.MessageType] = identity;
            await sender.SendMessageAsync(input);
            var received = await LiveServiceBusWait.ReceiveAsync(receiver, queue, ReceiveTimeout);
            Assert.Equal(input.MessageId, received.MessageId);
            await processor.ProcessAsync(received, new ReceiverMessageActions(receiver));
            Assert.Equal(0, handler.InvocationCount);

            var failed = await LiveServiceBusWait.ReceiveAsync(deadLetters, $"{queue}/$deadletterqueue", ReceiveTimeout);
            Assert.Equal(input.MessageId, failed.MessageId);
            Assert.Equal(reason, failed.DeadLetterReason);
            Assert.Contains($"ExceptionType={error.FullName}", failed.DeadLetterErrorDescription);
            Assert.Contains("ExceptionMessage=[REDACTED]", failed.DeadLetterErrorDescription);
            Assert.DoesNotContain(identity, failed.DeadLetterErrorDescription);
            await deadLetters.CompleteMessageAsync(failed);
        }
    }

    private static ServiceProvider BuildProvider<TMessage>(
        IMessageSerializer serializer,
        IAzureServiceBusSender sender,
        IHandleMessages<TMessage> handler,
        int immediateRetries,
        string? retryQueue = null,
        int delayedRetries = 0,
        bool redact = false)
        where TMessage : IMessage
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton(serializer);
        services.AddSingleton(sender);
        var routes = new AzureServiceBusTransportRoutes();
        if (retryQueue is not null)
        {
            routes.MapDelayedRetry<TMessage>(retryQueue);
        }

        services.AddSingleton(routes);
        services.AddSingleton<IHandleMessages<TMessage>>(handler);
        services.AddMiniBusAzureFunctions(options =>
        {
            options.EndpointName = "LiveAzureServiceBus";
            options.Recoverability.ImmediateRetries = immediateRetries;
            options.Recoverability.RedactExceptionMessages = redact;
            options.Recoverability.DeadLetterAfterRetriesExhausted = true;
            for (var i = 0; i < delayedRetries; i++)
            {
                options.Recoverability.DelayedRetries.Add(TimeSpan.FromSeconds(1));
            }
        });

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static async Task SendInputAsync<TMessage>(
        ServiceBusClient client,
        string queue,
        IMessageSerializer serializer,
        TMessage message)
        where TMessage : IMessage
    {
        var factory = new AzureServiceBusMessageFactory(serializer);
        var messageId = $"processing-{Guid.NewGuid():N}";
        var serviceBusMessage = factory.CreateMessage(
            message,
            typeof(TMessage),
            new Dictionary<string, string>
            {
                [HeaderNames.MessageId] = messageId,
                [HeaderNames.CorrelationId] = $"correlation-{Guid.NewGuid():N}",
                [HeaderNames.ContentType] = "application/json"
            });

        await using var sender = client.CreateSender(queue);
        await sender.SendMessageAsync(serviceBusMessage);
    }

    public sealed record SuccessfulCommand(Guid Id) : ICommand;

    public sealed record RetryCommand(Guid Id) : ICommand;

    public sealed record FailingCommand(Guid Id) : ICommand;

    private sealed class SuccessfulHandler(Func<CancellationToken, Task>? onFirstCall = null) : IHandleMessages<SuccessfulCommand>
    {
        public int InvocationCount { get; private set; }

        public Task Handle(
            SuccessfulCommand message,
            MiniBusContext context,
            CancellationToken cancellationToken)
        {
            InvocationCount++;
            return InvocationCount == 1 && onFirstCall is not null ? onFirstCall(cancellationToken) : Task.CompletedTask;
        }
    }

    private sealed class FailOnceHandler : IHandleMessages<RetryCommand>
    {
        public int InvocationCount { get; private set; }

        public Task Handle(
            RetryCommand message,
            MiniBusContext context,
            CancellationToken cancellationToken)
        {
            InvocationCount++;
            return InvocationCount == 1
                ? Task.FromException(new InvalidOperationException("transient live failure"))
                : Task.CompletedTask;
        }
    }

    private sealed class PermanentlyFailingHandler : IHandleMessages<FailingCommand>
    {
        public int InvocationCount { get; private set; }

        public Task Handle(
            FailingCommand message,
            MiniBusContext context,
            CancellationToken cancellationToken)
        {
            InvocationCount++;
            return Task.FromException(new InvalidOperationException("permanent live failure"));
        }
    }
}
