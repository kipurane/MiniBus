using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureFunctions.Settlement;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Contracts;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;

namespace MiniBus.AzureFunctions.Testing;

public enum ProcessorOperation { Send, Schedule, Complete, DeadLetter }

public sealed record RecordedDispatch(string Destination, ServiceBusMessage Message, DateTimeOffset? DueTime);

public sealed record RecordedSettlement(string MessageId, ProcessorOperation Operation, string? Reason, string? Description);

/// <summary>Drives one sequential scenario. Deliver recorded messages explicitly in the desired order.</summary>
public sealed class MiniBusProcessorHarness : IAzureServiceBusSender, IMiniBusMessageActions, IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly ScenarioClock _clock = new();
    private readonly List<RecordedDispatch> _dispatches = new();
    private readonly List<RecordedSettlement> _settlements = new();

    public MiniBusProcessorHarness(
        Action<IServiceCollection>? configureServices = null,
        Action<AzureServiceBusTransportRoutes>? configureRoutes = null,
        Action<MiniBusProcessorOptions>? configureProcessor = null,
        Action<SagaRegistry>? configureSagas = null,
        bool enableInbox = false,
        DateTimeOffset? start = null)
    {
        if (enableInbox && configureSagas is not null)
        {
            throw new ArgumentException("The sequential inbox cannot enlist saga persistence.", nameof(enableInbox));
        }

        _clock.Now = start?.ToUniversalTime() ?? DateTimeOffset.UnixEpoch;
        var routes = new AzureServiceBusTransportRoutes();
        configureRoutes?.Invoke(routes);
        var services = new ServiceCollection();
        services.AddSingleton(routes);
        services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton<IAzureServiceBusSender>(this);
        services.AddSingleton<AzureServiceBusMessageFactory>();
        services.AddSingleton<AzureServiceBusTransportDispatcher>();
        if (enableInbox)
        {
            services.AddSingleton<IMiniBusPersistenceSessionFactory>(new ScenarioInbox());
        }

        if (configureSagas is not null)
        {
            var registry = new SagaRegistry();
            configureSagas(registry);
            services.AddSingleton(registry);
            services.AddSingleton<ISagaPersistence, InMemorySagaPersistence>();
            services.AddSingleton<SagaInvoker>();
        }

        services.AddMiniBusAzureFunctions(options =>
        {
            configureProcessor?.Invoke(options);
            options.EnableSagas = configureSagas is not null;
            options.Persistence.EnableInbox = enableInbox;
            options.Persistence.EnableOutbox = false;
            options.TimeProvider = _clock;
            options.Audit.UtcNowProvider = _clock.GetUtcNow;
        });
        configureServices?.Invoke(services);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public DateTimeOffset UtcNow => _clock.Now;
    public IReadOnlyList<RecordedDispatch> Dispatches => _dispatches;
    public IReadOnlyList<RecordedSettlement> Settlements => _settlements;
    public Func<ProcessorOperation, Exception?>? Fault { get; set; }
    public IServiceProvider Services => _services;

    public void Advance(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.Zero);
        _clock.Now += duration;
    }

    public ServiceBusMessage CreateMessage<T>(T message, string messageId) where T : IMessage
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        return _services.GetRequiredService<AzureServiceBusMessageFactory>().CreateMessage(
            message, typeof(T), new Dictionary<string, string> { [MiniBusHeaderNames.MessageId] = messageId });
    }

    public Task DeliverAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var received = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: message.Body, messageId: message.MessageId, correlationId: message.CorrelationId,
            subject: message.Subject, contentType: message.ContentType,
            properties: new Dictionary<string, object>(message.ApplicationProperties));
        return _services.GetRequiredService<MiniBusProcessor>().ProcessAsync(received, this, cancellationToken);
    }

    Task IAzureServiceBusSender.SendAsync(string destination, ServiceBusMessage message, CancellationToken token)
    {
        Before(ProcessorOperation.Send, token);
        _dispatches.Add(new(destination, message, null));
        return Task.CompletedTask;
    }

    Task<long> IAzureServiceBusSender.ScheduleAsync(
        string destination, ServiceBusMessage message, DateTimeOffset dueTime, CancellationToken token)
    {
        Before(ProcessorOperation.Schedule, token);
        _dispatches.Add(new(destination, message, dueTime));
        return Task.FromResult((long)_dispatches.Count);
    }

    Task IMiniBusMessageActions.CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken token)
    {
        Before(ProcessorOperation.Complete, token);
        _settlements.Add(new(message.MessageId, ProcessorOperation.Complete, null, null));
        return Task.CompletedTask;
    }

    Task IMiniBusMessageActions.DeadLetterMessageAsync(
        ServiceBusReceivedMessage message, string reason, string? description, CancellationToken token)
    {
        Before(ProcessorOperation.DeadLetter, token);
        _settlements.Add(new(message.MessageId, ProcessorOperation.DeadLetter, reason, description));
        return Task.CompletedTask;
    }

    private void Before(ProcessorOperation operation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Fault?.Invoke(operation) is { } exception)
        {
            throw exception;
        }
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    private sealed class ScenarioClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
