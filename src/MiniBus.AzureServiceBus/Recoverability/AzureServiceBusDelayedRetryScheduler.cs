using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Azure.Messaging.ServiceBus;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Recoverability;
using MiniBusMessageHeaders = MiniBus.Core.Headers.MiniBusMessageHeaders;

namespace MiniBus.AzureServiceBus.Recoverability;

public sealed class AzureServiceBusDelayedRetryScheduler : IAzureServiceBusDelayedRetryScheduler
{
    private readonly AzureServiceBusTransportRoutes _routes;
    private readonly IAzureServiceBusSender _sender;

    public AzureServiceBusDelayedRetryScheduler(
        AzureServiceBusTransportRoutes routes,
        IAzureServiceBusSender sender)
    {
        _routes = routes;
        _sender = sender;
    }

    public Task<long> ScheduleRetryAsync(
        ServiceBusReceivedMessage receivedMessage,
        Type messageType,
        DateTimeOffset scheduledEnqueueTime,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receivedMessage);
        ArgumentNullException.ThrowIfNull(messageType);
        ArgumentNullException.ThrowIfNull(headers);

        var destination = GetRetryDestination(messageType);
        var retryMessage = CreateRetryMessage(receivedMessage, headers, destination);

        return _sender.ScheduleAsync(destination, retryMessage, scheduledEnqueueTime, cancellationToken);
    }

    private string GetRetryDestination(Type messageType)
    {
        try
        {
            return _routes.GetDelayedRetryQueue(messageType);
        }
        catch (Exception exception)
        {
            throw new AzureServiceBusDelayedRetryDestinationException(messageType, exception);
        }
    }

    private ServiceBusMessage CreateRetryMessage(
        ServiceBusReceivedMessage receivedMessage,
        IReadOnlyDictionary<string, string> headers,
        string destination)
    {
        var originalId = MiniBusOriginalMessageId.Resolve(headers, receivedMessage.MessageId)
            ?? throw new InvalidOperationException("A delayed retry requires a message ID.");
        var attempt = headers.GetValueOrDefault(MiniBusRecoverabilityHeaderNames.DelayedAttempt, "1");
        if (!int.TryParse(attempt, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
        {
            throw new InvalidOperationException("A delayed retry requires a positive attempt number.");
        }

        // Exclude the due time so rescheduling after an ambiguous acknowledgement uses the same ID.
        var key = FormattableString.Invariant($"{destination.Length}:{destination}:{number}:{originalId}");
        var retryId = "retry-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var retryHeaders = MiniBusMessageHeaders.WithMessageId(headers, retryId);
        retryHeaders[MiniBusRecoverabilityHeaderNames.OriginalMessageId] = originalId;
        retryHeaders[MiniBusRecoverabilityHeaderNames.DelayedAttempt] = number.ToString(CultureInfo.InvariantCulture);
        retryHeaders[MiniBusHeaderNames.CorrelationId] = MiniBusMessageHeaders.ResolveCorrelationId(
            headers, receivedMessage.CorrelationId, receivedMessage.MessageId) ?? originalId;

        AzureServiceBusHeaderMapper.ApplyReceivedSession(receivedMessage, retryHeaders);
        _routes.ValidateSession(destination, retryHeaders);

        if (!retryHeaders.ContainsKey(MiniBusHeaderNames.ContentType)
            && !string.IsNullOrWhiteSpace(receivedMessage.ContentType))
        {
            retryHeaders[MiniBusHeaderNames.ContentType] = receivedMessage.ContentType;
        }

        var retryMessage = new ServiceBusMessage(receivedMessage.Body)
        {
            MessageId = retryId,
            CorrelationId = retryHeaders[MiniBusHeaderNames.CorrelationId],
            ContentType = retryHeaders.GetValueOrDefault(MiniBusHeaderNames.ContentType, receivedMessage.ContentType),
            Subject = retryHeaders.GetValueOrDefault(MiniBusHeaderNames.MessageType, receivedMessage.Subject)
        };

        AzureServiceBusHeaderMapper.ApplyHeaders(retryMessage, retryHeaders);

        return retryMessage;
    }
}
