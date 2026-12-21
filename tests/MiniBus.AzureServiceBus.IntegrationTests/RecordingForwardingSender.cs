using Azure.Messaging.ServiceBus;
using MiniBus.AzureServiceBus.Dispatching;

namespace MiniBus.AzureServiceBus.IntegrationTests;

internal sealed class RecordingForwardingSender : IAzureServiceBusSender
{
    private readonly IAzureServiceBusSender _inner;

    public RecordingForwardingSender(IAzureServiceBusSender inner)
    {
        _inner = inner;
    }

    public List<string?> MessageIds { get; } = [];

    public int ScheduleCount { get; private set; }

    public Task SendAsync(
        string destination,
        ServiceBusMessage message,
        CancellationToken cancellationToken = default)
    {
        MessageIds.Add(message.MessageId);
        return _inner.SendAsync(destination, message, cancellationToken);
    }

    public Task<long> ScheduleAsync(
        string destination,
        ServiceBusMessage message,
        DateTimeOffset scheduledEnqueueTime,
        CancellationToken cancellationToken = default)
    {
        MessageIds.Add(message.MessageId);
        ScheduleCount++;
        return _inner.ScheduleAsync(destination, message, scheduledEnqueueTime, cancellationToken);
    }
}
