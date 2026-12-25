using Azure.Messaging.ServiceBus;
using MiniBus.Core.Headers;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.AzureServiceBus.Tests;

public sealed class DeadLetterReaderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("orders")]
    public async Task Peek_SelectsDeadLetterSubqueueAndProjectsOnlyOperationalMetadata(string? topic)
    {
        using var cancellation = new CancellationTokenSource();
        var client = new Client();
        await using var reader = new AzureServiceBusDeadLetterReader(client);

        var result = Assert.Single(await reader.PeekAsync("billing", topic, 17, cancellation.Token));

        Assert.Equal(("billing", topic, SubQueue.DeadLetter), client.Target);
        Assert.Equal((17, cancellation.Token), client.Receiver.PeekRequest);
        Assert.Equal(new MiniBusDeadLetterMessage("m1", "c1", Receiver.EnqueuedUtc, 42, "order.received"), result);
        Assert.True(client.Receiver.Disposed);
    }

    [Theory]
    [InlineData("broker", "primary", "subject", "broker", "primary")]
    [InlineData(null, null, "subject", "header", "subject")]
    [InlineData(" ", " ", null, "header", "first")]
    public async Task Peek_ResolvesOnlySelectedMetadata(
        string? correlation, string? type, string? subject, string expectedCorrelation, string expectedType)
    {
        var client = new Client();
        var properties = new Dictionary<string, object>
        {
            [MiniBusHeaderNames.CorrelationId] = "header",
            [MiniBusHeaderNames.EnclosedMessageTypes] = "; first ; private",
            ["other"] = "private",
            ["Diagnostic-Id"] = "invalid"
        };
        if (type is not null)
        {
            properties[MiniBusHeaderNames.MessageType] = type;
        }

        client.Receiver.Message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            correlationId: correlation, subject: subject, properties: properties);
        await using var reader = new AzureServiceBusDeadLetterReader(client);

        var message = Assert.Single(await reader.PeekAsync("billing", null, 1));

        Assert.Equal(expectedCorrelation, message.CorrelationId);
        Assert.Equal(expectedType, message.MessageIdentity);
        Assert.Null(message.TraceId);
    }

    [Theory]
    [InlineData("MiniBus retries exhausted", DeadLetterCategory.RetriesExhausted, "Diagnostic-Id")]
    [InlineData("MiniBus permanent failure", DeadLetterCategory.PermanentFailure, "traceparent")]
    [InlineData("MaxDeliveryCountExceeded", DeadLetterCategory.MaxDeliveryCountExceeded, "Diagnostic-Id")]
    [InlineData("MiniBus permanent failure private", DeadLetterCategory.Other, "traceparent")]
    public async Task Peek_RestrictsGroupingMetadata(string reason, DeadLetterCategory category, string header)
    {
        const string trace = "1234567890abcdef1234567890abcdef";
        var client = new Client();
        client.Receiver.Message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            deliveryCount: 6, properties: new Dictionary<string, object>
            {
                ["DeadLetterReason"] = reason,
                [header] = $"00-{trace}-1234567890abcdef-01",
                ["DeadLetterErrorDescription"] = "private"
            });
        await using var reader = new AzureServiceBusDeadLetterReader(client);

        var message = Assert.Single(await reader.PeekAsync("billing", null, 1));

        Assert.Equal(category, message.Category);
        Assert.Equal(6, message.DeliveryCount);
        Assert.Equal(trace, message.TraceId);
        Assert.DoesNotContain("private", message.ToString());
        Assert.DoesNotContain(trace, System.Text.Json.JsonSerializer.Serialize(message));
    }

    [Theory]
    [InlineData("legacy", "1234567890abcdef1234567890abcdef")]
    [InlineData("00-abcdef1234567890abcdef1234567890-1234567890abcdef-01", "abcdef1234567890abcdef1234567890")]
    public async Task Peek_UsesFirstValidParentWithoutMessageIdentity(string diagnosticId, string expectedTrace)
    {
        var client = new Client();
        client.Receiver.Message = ServiceBusModelFactory.ServiceBusReceivedMessage(
            properties: new Dictionary<string, object>
            {
                ["Diagnostic-Id"] = diagnosticId,
                ["traceparent"] = "00-1234567890abcdef1234567890abcdef-1234567890abcdef-01"
            });
        await using var reader = new AzureServiceBusDeadLetterReader(client);

        var message = Assert.Single(await reader.PeekAsync("billing", null, 1));

        Assert.Null(message.MessageIdentity);
        Assert.Equal(expectedTrace, message.TraceId);
    }

    private sealed class Client : ServiceBusClient
    {
        public Receiver Receiver { get; } = new();
        public (string Name, string? Topic, SubQueue SubQueue) Target { get; private set; }

        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options)
        {
            Target = (queueName, null, options.SubQueue);
            return Receiver;
        }

        public override ServiceBusReceiver CreateReceiver(
            string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            Target = (subscriptionName, topicName, options.SubQueue);
            return Receiver;
        }
    }

    private sealed class Receiver : ServiceBusReceiver
    {
        public static readonly DateTimeOffset EnqueuedUtc = DateTimeOffset.UnixEpoch.AddMinutes(10);

        public (int Limit, CancellationToken Token) PeekRequest { get; private set; }

        public ServiceBusReceivedMessage? Message { get; set; }

        public bool Disposed { get; private set; }

        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekMessagesAsync(
            int maxMessages, long? fromSequenceNumber = null, CancellationToken cancellationToken = default)
        {
            PeekRequest = (maxMessages, cancellationToken);
            var message = Message ?? ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString("private payload"),
                messageId: "m1",
                correlationId: "c1",
                sequenceNumber: 42,
                enqueuedTime: EnqueuedUtc,
                properties: new Dictionary<string, object>
                {
                    [MiniBusHeaderNames.MessageType] = "order.received",
                    ["private-property"] = "private value",
                    ["DeadLetterErrorDescription"] = "private diagnostic"
                });
            return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>([message]);
        }

        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
