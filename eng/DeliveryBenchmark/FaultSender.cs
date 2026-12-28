using Azure.Messaging.ServiceBus;
using MiniBus.AzureServiceBus.Dispatching;

namespace MiniBus.DeliveryBenchmark;

internal sealed class InjectedFailure : Exception;

internal sealed class FaultSender(IAzureServiceBusSender sender, bool enabled) : IAzureServiceBusSender
{
    private int accepted;
    private int beforeSend;
    private int afterSend;

    public void Verify(int settled)
    {
        if (accepted != settled)
        {
            throw new InvalidOperationException($"Broker accepted {accepted} sends but the receiver settled {settled}.");
        }
        if (enabled && (beforeSend != 2 || afterSend != 2))
        {
            throw new InvalidOperationException("Expected one retry of each injected failure.");
        }
    }

    public async Task SendAsync(string destination, ServiceBusMessage message, CancellationToken cancellationToken)
    {
        var index = enabled ? (string)message.ApplicationProperties["BenchmarkIndex"] : null;
        if (index == "0" && Interlocked.Increment(ref beforeSend) == 1)
        {
            throw new InjectedFailure();
        }
        await sender.SendAsync(destination, message, cancellationToken);
        Interlocked.Increment(ref accepted);
        if (index == "1" && Interlocked.Increment(ref afterSend) == 1)
        {
            throw new InjectedFailure();
        }
    }

    public Task<long> ScheduleAsync(string destination, ServiceBusMessage message, DateTimeOffset scheduledEnqueueTime,
        CancellationToken cancellationToken) => throw new NotSupportedException();
}
