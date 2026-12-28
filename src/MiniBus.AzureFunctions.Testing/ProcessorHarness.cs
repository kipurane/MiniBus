using System.Runtime.CompilerServices;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Contracts;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;

namespace MiniBus.AzureFunctions.Testing;

public sealed class ProcessorScenario
{
    public IServiceCollection Services { get; } = new ServiceCollection();
    public AzureServiceBusTransportRoutes Routes { get; } = new();
    public SagaRegistry Sagas { get; } = new();
    public bool EnableInbox { get; set; }
    public DateTimeOffset StartTime { get; set; } = DateTimeOffset.UnixEpoch;
    public Action<MiniBusProcessorOptions>? ConfigureProcessor { get; set; }
}

/// <summary>One endpoint per scenario. Await each delivery before starting the next.</summary>
public sealed class ProcessorHarness : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private readonly ScenarioClock _clock;
    private readonly ConditionalWeakTable<ServiceBusMessage, string> _generatedIds = new();
    private readonly Func<AzureServiceBusMessageFactory> _messageFactory;
    private readonly Func<IMessageSerializer> _serializer;
    private readonly Func<MiniBusProcessor> _processor;

    public ProcessorHarness(Action<ProcessorScenario> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var scenario = new ProcessorScenario();
        var services = scenario.Services;
        services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
        configure(scenario);

        _clock = new ScenarioClock(scenario.StartTime);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton(scenario.Routes);
        services.AddSingleton<IAzureServiceBusSender>(Broker);
        services.AddSingleton<AzureServiceBusMessageFactory>();
        services.AddSingleton<AzureServiceBusTransportDispatcher>();
        services.AddSingleton<ISagaPersistence, InMemorySagaPersistence>();
        if (scenario.EnableInbox)
        {
            services.AddSingleton<IMiniBusPersistenceSessionFactory, ScenarioInbox>();
        }

        var enableSagas = scenario.Sagas.Definitions.Count > 0;
        if (enableSagas)
        {
            services.AddSingleton(scenario.Sagas);
            services.AddSingleton<SagaInvoker>();
        }

        services.AddMiniBusAzureFunctions(options =>
        {
            options.Clock = _clock;
            scenario.ConfigureProcessor?.Invoke(options);
            options.EnableSagas = enableSagas;
            options.Persistence.EnableInbox = scenario.EnableInbox;
            options.Persistence.EnableOutbox = false;
            options.Clock = _clock;
            options.Audit.UtcNowProvider = _clock.GetUtcNow;
        });
        _provider = services.BuildServiceProvider(validateScopes: true);
        // Keep the provider disposable even if a user registration fails on first resolution.
        _messageFactory = _provider.GetRequiredService<AzureServiceBusMessageFactory>;
        _serializer = _provider.GetRequiredService<IMessageSerializer>;
        _processor = _provider.GetRequiredService<MiniBusProcessor>;
    }

    public RecordingBroker Broker { get; } = new();
    public DateTimeOffset UtcNow => _clock.GetUtcNow();

    public void Advance(TimeSpan elapsed) => _clock.Advance(elapsed);

    public ServiceBusMessage CreateMessage(IMessage message, IReadOnlyDictionary<string, string>? headers = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        return _messageFactory().CreateMessage(message, message.GetType(), headers);
    }

    public T ReadBody<T>(ServiceBusMessage message) where T : IMessage
    {
        ArgumentNullException.ThrowIfNull(message);
        return (T)_serializer().Deserialize(message.Body, typeof(T));
    }

    public Task DeliverAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        var received = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: message.Body,
            messageId: string.IsNullOrWhiteSpace(message.MessageId)
                ? _generatedIds.GetValue(message, static _ => Guid.NewGuid().ToString("N"))
                : message.MessageId,
            sessionId: message.SessionId,
            correlationId: message.CorrelationId,
            subject: message.Subject,
            contentType: message.ContentType,
            properties: new Dictionary<string, object>(message.ApplicationProperties));
        return _processor().ProcessAsync(received, Broker, cancellationToken);
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    private sealed class ScenarioClock : TimeProvider
    {
        private readonly DateTimeOffset _start;
        private DateTimeOffset _now;

        public ScenarioClock(DateTimeOffset start)
        {
            _start = start.ToUniversalTime();
            _now = _start;
        }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => (_now - _start).Ticks;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan elapsed)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
            _now = _now.Add(elapsed);
        }
    }
}
