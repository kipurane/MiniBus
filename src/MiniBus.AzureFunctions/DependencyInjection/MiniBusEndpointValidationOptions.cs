using System.Reflection;
using Microsoft.Azure.Functions.Worker;
using MiniBus.Core.Contracts;

namespace MiniBus.AzureFunctions.DependencyInjection;

public sealed class MiniBusEndpointValidationOptions
{
    internal sealed record Input(Type Contract, string Destination, string? Subscription, string? Identity, bool? RequiresSession, bool Retry = false);

    internal List<Input> Inputs { get; } = new();
    internal HashSet<Type> IgnoredEvents { get; } = new();

    internal List<ServiceBusTriggerAttribute> Triggers { get; } = new();
    internal bool CheckTriggers { get; private set; }

    public void IncludeTriggersFrom<TFunction>() => IncludeTriggers(typeof(TFunction));

    public void IncludeTriggersFromAssemblyOf<TMarker>()
    {
        foreach (var type in typeof(TMarker).Assembly.GetTypes())
        {
            IncludeTriggers(type);
        }
    }

    private void IncludeTriggers(Type type)
    {
        CheckTriggers = true;
        Triggers.AddRange(type.GetMethods()
            .Where(method => method.IsDefined(typeof(FunctionAttribute)))
            .SelectMany(method => method.GetParameters())
            .SelectMany(parameter => parameter.GetCustomAttributes<ServiceBusTriggerAttribute>()));
    }

    /// <summary>Name of the timer, manual drain or external service responsible for durable dispatch.</summary>
    public string? ExternalOutboxOwner { get; set; }

    public void Queue<TMessage>(string queue, string? identity = null) where TMessage : IMessage =>
        AddQueue<TMessage>(queue, null, identity);

    public void Queue<TMessage>(string queue, bool requiresSession, string? identity = null) where TMessage : IMessage =>
        AddQueue<TMessage>(queue, requiresSession, identity);

    private void AddQueue<TMessage>(string queue, bool? requiresSession, string? identity) where TMessage : IMessage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        Inputs.Add(new(typeof(TMessage), queue, null, identity, requiresSession));
    }

    public void RetryQueue<TMessage>(string queue) where TMessage : IMessage =>
        AddRetryQueue<TMessage>(queue, null);

    public void RetryQueue<TMessage>(string queue, bool requiresSession) where TMessage : IMessage =>
        AddRetryQueue<TMessage>(queue, requiresSession);

    private void AddRetryQueue<TMessage>(string queue, bool? requiresSession) where TMessage : IMessage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        Inputs.Add(new(typeof(TMessage), queue, null, null, requiresSession, Retry: true));
    }

    public void Subscription<TEvent>(string topic, string subscription, string? identity = null) where TEvent : IEvent =>
        AddSubscription<TEvent>(topic, subscription, null, identity);

    public void Subscription<TEvent>(string topic, string subscription, bool requiresSession, string? identity = null) where TEvent : IEvent =>
        AddSubscription<TEvent>(topic, subscription, requiresSession, identity);

    private void AddSubscription<TEvent>(string topic, string subscription, bool? requiresSession, string? identity) where TEvent : IEvent
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription);
        Inputs.Add(new(typeof(TEvent), topic, subscription, identity, requiresSession));
    }

    /// <summary>Permit an event with no consumer. This does not suppress registered consumers.</summary>
    public void AllowUnhandledEvent<TEvent>() where TEvent : IEvent => IgnoredEvents.Add(typeof(TEvent));
}
