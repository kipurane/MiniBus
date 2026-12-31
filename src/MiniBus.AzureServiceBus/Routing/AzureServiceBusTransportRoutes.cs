using MiniBus.Core.Contracts;

namespace MiniBus.AzureServiceBus.Routing;

public sealed class AzureServiceBusTransportRoutes
{
    private readonly Dictionary<Type, string> _commandQueues = new();
    private readonly Dictionary<Type, string> _eventTopics = new();
    private readonly Dictionary<Type, string> _scheduledDestinations = new();
    private readonly Dictionary<Type, string> _delayedRetryQueues = new();

    private readonly HashSet<string> _sessionDestinations = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Configured mappings, including the effective destination of explicit schedule mappings.</summary>
    public IEnumerable<(Type Contract, string Operation, string Destination, bool RequiresSession)> DescribeRoutes()
    {
        foreach (var (operation, routes) in new[]
        {
            ("send", _commandQueues), ("publish", _eventTopics),
            ("schedule", _scheduledDestinations), ("retry", _delayedRetryQueues)
        })
        {
            foreach (var (contract, mapped) in routes)
            {
                var destination = operation == "schedule" ? GetScheduledDestination(contract) : mapped;
                yield return (contract, operation, destination, _sessionDestinations.Contains(destination));
            }
        }
    }

    public void RequireSession(string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        _sessionDestinations.Add(destination);
    }

    internal void ValidateSession(string destination, IReadOnlyDictionary<string, string>? headers)
    {
        if (!_sessionDestinations.Contains(destination)) return;

        // Only the exact wire header counts, even for case-insensitive caller dictionaries.
        if (headers is null || !headers.Keys.Contains(Core.Headers.MiniBusHeaderNames.SessionId, StringComparer.Ordinal))
        {
            throw new InvalidOperationException($"Destination '{destination}' requires a session ID.");
        }
    }

    public void MapDelayedRetry<TMessage>(string queue)
        where TMessage : IMessage
    {
        MapDelayedRetry(typeof(TMessage), queue);
    }

    public void MapDelayedRetry(Type messageType, string queue)
    {
        ValidateMessageType<IMessage>(messageType, nameof(messageType));
        AddRoute(_delayedRetryQueues, messageType, queue);
    }

    public void MapCommand<TCommand>(string queue)
        where TCommand : ICommand
    {
        MapCommand(typeof(TCommand), queue);
    }

    public void MapCommand(Type commandType, string queue)
    {
        ValidateMessageType<ICommand>(commandType, nameof(commandType));
        AddRoute(_commandQueues, commandType, queue);
    }

    public void MapEvent<TEvent>(string topic)
        where TEvent : IEvent
    {
        MapEvent(typeof(TEvent), topic);
    }

    public void MapEvent(Type eventType, string topic)
    {
        ValidateMessageType<IEvent>(eventType, nameof(eventType));
        AddRoute(_eventTopics, eventType, topic);
    }

    public void MapScheduledMessage<TMessage>(string destination)
        where TMessage : IMessage
    {
        MapScheduledMessage(typeof(TMessage), destination);
    }

    public void MapScheduledMessage(Type messageType, string destination)
    {
        ValidateMessageType<IMessage>(messageType, nameof(messageType));
        AddRoute(_scheduledDestinations, messageType, destination);
    }

    public string GetCommandQueue(Type commandType)
    {
        ValidateMessageType<ICommand>(commandType, nameof(commandType));
        return GetRoute(_commandQueues, commandType, "send");
    }

    public string GetEventTopic(Type eventType)
    {
        ValidateMessageType<IEvent>(eventType, nameof(eventType));
        return GetRoute(_eventTopics, eventType, "publish");
    }

    public string GetDelayedRetryQueue(Type messageType)
    {
        ValidateMessageType<IMessage>(messageType, nameof(messageType));

        if (!_delayedRetryQueues.TryGetValue(messageType, out var queue))
        {
            if (typeof(IEvent).IsAssignableFrom(messageType))
            {
                throw new AzureServiceBusRouteNotFoundException(messageType, "delayed retry");
            }

            queue = GetScheduledDestination(messageType);
        }

        if (_eventTopics.Values.Contains(queue, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Delayed retry destination '{queue}' is a publish topic.");
        }

        return queue;
    }

    public string GetScheduledDestination(Type messageType)
    {
        ValidateMessageType<IMessage>(messageType, nameof(messageType));

        if (typeof(ICommand).IsAssignableFrom(messageType) && _commandQueues.TryGetValue(messageType, out var queue))
        {
            return queue;
        }

        if (typeof(IEvent).IsAssignableFrom(messageType) && _eventTopics.TryGetValue(messageType, out var topic))
        {
            return topic;
        }

        return GetRoute(_scheduledDestinations, messageType, "schedule");
    }

    private static void AddRoute(Dictionary<Type, string> routes, Type messageType, string destination)
    {
        if (string.IsNullOrWhiteSpace(destination))
        {
            throw new ArgumentException("Destination must be provided.", nameof(destination));
        }

        if (routes.TryGetValue(messageType, out var existingDestination))
        {
            if (!string.Equals(existingDestination, destination, StringComparison.Ordinal))
            {
                throw new AzureServiceBusRouteConflictException(messageType, existingDestination, destination);
            }

            return;
        }

        routes.Add(messageType, destination);
    }

    private static string GetRoute(Dictionary<Type, string> routes, Type messageType, string operation)
    {
        if (routes.TryGetValue(messageType, out var destination))
        {
            return destination;
        }

        throw new AzureServiceBusRouteNotFoundException(messageType, operation);
    }

    private static void ValidateMessageType<TContract>(Type messageType, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(messageType);

        if (!typeof(TContract).IsAssignableFrom(messageType))
        {
            throw new ArgumentException($"Type '{messageType.FullName}' must implement {typeof(TContract).FullName}.", parameterName);
        }
    }
}
