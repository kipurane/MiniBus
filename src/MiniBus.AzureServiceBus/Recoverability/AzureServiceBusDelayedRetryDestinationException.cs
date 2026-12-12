namespace MiniBus.AzureServiceBus.Recoverability;

public sealed class AzureServiceBusDelayedRetryDestinationException : InvalidOperationException
{
    public AzureServiceBusDelayedRetryDestinationException(Type messageType, Exception innerException)
        : base($"Unable to resolve an Azure Service Bus delayed retry destination for message type '{messageType.FullName}'. Use MapDelayedRetry to configure a queue consumed by this endpoint. Events require an explicit retry queue.", innerException)
    {
        MessageType = messageType;
    }

    public Type MessageType { get; }
}
