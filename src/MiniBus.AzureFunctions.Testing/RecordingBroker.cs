using Azure.Messaging.ServiceBus;
using MiniBus.AzureFunctions.Settlement;
using MiniBus.AzureServiceBus.Dispatching;

namespace MiniBus.AzureFunctions.Testing;

public enum BrokerOperation { Send, Schedule, Complete, DeadLetter }

public sealed record DispatchAttempt(
    string Destination, ServiceBusMessage Message, DateTimeOffset? DueTime, Exception? Failure);

public sealed record SettlementAttempt(
    ServiceBusReceivedMessage Message, string? DeadLetterReason, string? Description, Exception? Failure);

public sealed class RecordingBroker : IAzureServiceBusSender, IMiniBusMessageActions
{
    private readonly List<DispatchAttempt> _dispatches = new();
    private readonly List<SettlementAttempt> _settlements = new();
    private readonly Dictionary<BrokerOperation, Queue<Exception>> _failures = new();

    public IReadOnlyList<DispatchAttempt> Dispatches => _dispatches;
    public IReadOnlyList<SettlementAttempt> Settlements => _settlements;

    public void FailNext(BrokerOperation operation, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (!_failures.TryGetValue(operation, out var queue))
        {
            _failures[operation] = queue = new();
        }

        queue.Enqueue(failure);
    }

    Task IAzureServiceBusSender.SendAsync(string destination, ServiceBusMessage message, CancellationToken cancellationToken)
        => Dispatch(destination, message, null, cancellationToken);

    Task<long> IAzureServiceBusSender.ScheduleAsync(string destination, ServiceBusMessage message,
        DateTimeOffset scheduledEnqueueTime, CancellationToken cancellationToken)
        => Dispatch(destination, message, scheduledEnqueueTime, cancellationToken);

    Task IMiniBusMessageActions.CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken)
        => Settle(message, null, null, cancellationToken);

    Task IMiniBusMessageActions.DeadLetterMessageAsync(ServiceBusReceivedMessage message, string deadLetterReason,
        string? deadLetterErrorDescription, CancellationToken cancellationToken)
        => Settle(message, deadLetterReason, deadLetterErrorDescription, cancellationToken);

    private Task<long> Dispatch(string destination, ServiceBusMessage message, DateTimeOffset? dueTime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var failure = TakeFailure(dueTime.HasValue ? BrokerOperation.Schedule : BrokerOperation.Send);
        _dispatches.Add(new(destination, message, dueTime, failure));
        return failure is null ? Task.FromResult((long)_dispatches.Count) : Task.FromException<long>(failure);
    }

    private Task Settle(ServiceBusReceivedMessage message, string? reason, string? description, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var failure = TakeFailure(reason is null ? BrokerOperation.Complete : BrokerOperation.DeadLetter);
        _settlements.Add(new(message, reason, description, failure));
        return failure is null ? Task.CompletedTask : Task.FromException(failure);
    }

    private Exception? TakeFailure(BrokerOperation operation)
        => _failures.TryGetValue(operation, out var queue) && queue.TryDequeue(out var failure) ? failure : null;
}
