using MiniBus.Core.Context;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Persistence;
using MiniBus.Core.Recoverability;

namespace MiniBus.AzureFunctions.Processing;

internal sealed class MiniBusReceivedMessageContext : MiniBusContext
{
    private readonly TimeProvider _clock;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly ISet<string> _sensitiveHeaders;
    private readonly IServiceProvider _serviceProvider;
    private readonly MiniBusOutboxOperationCollector? _outboxCollector;
    private IReadOnlyDictionary<string, string>? _outgoingHeaderTemplate;
    private AzureServiceBusTransportDispatcher? _dispatcher;

    public MiniBusReceivedMessageContext(
        MiniBusProcessorOptions options,
        string messageId,
        string correlationId,
        string? causationId,
        IReadOnlyDictionary<string, string> headers,
        IServiceProvider serviceProvider,
        MiniBusOutboxOperationCollector? outboxCollector = null)
    {
        _clock = options.TimeProvider;
        EndpointName = options.EndpointName;
        _sensitiveHeaders = options.SensitiveHeaders;
        MessageId = messageId;
        CorrelationId = correlationId;
        CausationId = causationId;
        _headers = headers;
        _serviceProvider = serviceProvider;
        _outboxCollector = outboxCollector;
    }

    public override DateTimeOffset UtcNow => _clock.GetUtcNow();

    public override string EndpointName { get; }

    public override string MessageId { get; }

    public override string CorrelationId { get; }

    public override string? CausationId { get; }

    public override IReadOnlyDictionary<string, string> Headers => _headers;

    public override Task Send<TCommand>(TCommand command, CancellationToken cancellationToken = default)
    {
        if (_outboxCollector is not null)
        {
            _outboxCollector.Add(new MiniBusOutboxOperation(
                MiniBusOutboxOperationKind.Send,
                command,
                typeof(TCommand),
                CreateOutgoingHeaders(),
                DueTime: null));

            return Task.CompletedTask;
        }

        return GetDispatcher().SendAsync(command, CreateOutgoingHeaders(), cancellationToken);
    }

    public override Task Publish<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
    {
        if (_outboxCollector is not null)
        {
            _outboxCollector.Add(new MiniBusOutboxOperation(
                MiniBusOutboxOperationKind.Publish,
                @event,
                typeof(TEvent),
                CreateOutgoingHeaders(),
                DueTime: null));

            return Task.CompletedTask;
        }

        return GetDispatcher().PublishAsync(@event, CreateOutgoingHeaders(), cancellationToken);
    }

    public override async Task Schedule<TMessage>(TMessage message, DateTimeOffset dueTime, CancellationToken cancellationToken = default)
    {
        if (_outboxCollector is not null)
        {
            _outboxCollector.Add(new MiniBusOutboxOperation(
                MiniBusOutboxOperationKind.Schedule,
                message,
                typeof(TMessage),
                CreateOutgoingHeaders(),
                dueTime));

            return;
        }

        await GetDispatcher()
            .ScheduleAsync(message, dueTime, CreateOutgoingHeaders(), cancellationToken)
            .ConfigureAwait(false);
    }

    private AzureServiceBusTransportDispatcher GetDispatcher()
    {
        return _dispatcher ??= _serviceProvider.GetService(typeof(AzureServiceBusTransportDispatcher)) as AzureServiceBusTransportDispatcher
                              ?? throw new InvalidOperationException("Azure Service Bus transport dispatch is not configured for MiniBus Azure Functions processing.");
    }

    private IReadOnlyDictionary<string, string> CreateOutgoingHeaders()
    {
        return new Dictionary<string, string>(GetOutgoingHeaderTemplate(), StringComparer.Ordinal);
    }

    private IReadOnlyDictionary<string, string> GetOutgoingHeaderTemplate()
    {
        if (_outgoingHeaderTemplate is not null)
        {
            return _outgoingHeaderTemplate;
        }

        // Only new operations use this template. Recovery needs the original delivery headers.
        var outgoingHeaders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [MiniBusHeaderNames.CorrelationId] = CorrelationId,
            [MiniBusHeaderNames.CausationId] = MessageId
        };

        foreach (var (name, value) in _headers)
        {
            if (!IsDeliveryHeader(name) && !_sensitiveHeaders.Contains(name))
            {
                outgoingHeaders.TryAdd(name, value);
            }
        }

        _outgoingHeaderTemplate = outgoingHeaders;
        return outgoingHeaders;
    }

    private static bool IsDeliveryHeader(string name) =>
        name is MiniBusHeaderNames.MessageId
            or MiniBusHeaderNames.MessageType
            or MiniBusHeaderNames.EnclosedMessageTypes
            or MiniBusHeaderNames.ContentType
            or MiniBusRecoverabilityHeaderNames.OriginalMessageId
        || name.StartsWith("MiniBus.Retry.", StringComparison.Ordinal)
        || name.StartsWith("MiniBus.Exception.", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MiniBus.ClaimCheck.", StringComparison.Ordinal);
}
