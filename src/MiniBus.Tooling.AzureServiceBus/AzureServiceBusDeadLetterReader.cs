using Azure.Messaging.ServiceBus;
using MiniBus.Core.Headers;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.AzureServiceBus;

public sealed class AzureServiceBusDeadLetterReader(ServiceBusClient client) : IMiniBusDeadLetterReader, IAsyncDisposable
{
    public const int MaximumPeekLimit = 100;
    private readonly bool _ownsClient;

    public AzureServiceBusDeadLetterReader(string connectionString) : this(new ServiceBusClient(connectionString))
    {
        _ownsClient = true;
    }

    public async Task<IReadOnlyList<MiniBusDeadLetterMessage>> PeekAsync(
        string entityName, string? topic, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumPeekLimit);

        var options = new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter };
        await using var receiver = topic is null
            ? client.CreateReceiver(entityName, options)
            : client.CreateReceiver(topic, entityName, options);

        var messages = await receiver.PeekMessagesAsync(limit, cancellationToken: cancellationToken).ConfigureAwait(false);
        return messages.Take(limit).Select(message => new MiniBusDeadLetterMessage(
            message.MessageId,
            NonBlank(message.CorrelationId) ?? Header(message, MiniBusHeaderNames.CorrelationId),
            message.EnqueuedTime,
            message.SequenceNumber,
            Header(message, MiniBusHeaderNames.MessageType)
                ?? NonBlank(message.Subject)
                ?? Header(message, MiniBusHeaderNames.EnclosedMessageTypes)?
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault())).ToArray();
    }

    private static string? Header(ServiceBusReceivedMessage message, string name) =>
        NonBlank(message.ApplicationProperties.GetValueOrDefault(name) as string);

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public ValueTask DisposeAsync() => _ownsClient ? client.DisposeAsync() : ValueTask.CompletedTask;
}
