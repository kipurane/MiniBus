using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using MiniBus.AzureFunctions.Settlement;
using MiniBus.Core.ClaimCheck;
using MiniBus.Core.Persistence;
using MiniBus.Core.Recoverability;

namespace MiniBus.AzureFunctions.Processing.Pipeline;

internal sealed class MiniBusProcessingContext
{
    private static readonly IReadOnlyDictionary<string, string> EmptyHeaders =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public MiniBusProcessingContext(
        ServiceBusReceivedMessage message,
        MiniBusProcessorOptions options,
        IMiniBusMessageActions? actions = null)
    {
        Message = message;
        Options = options;
        Actions = actions;
    }

    public ServiceBusReceivedMessage Message { get; }

    public BinaryData Body => ResolvedPayload ?? Message.Body;

    public BinaryData? ResolvedPayload { get; set; }

    public MiniBusProcessorOptions Options { get; }

    public IMiniBusMessageActions? Actions { get; }

    public IReadOnlyDictionary<string, string> Headers { get; set; } =
        EmptyHeaders;

    public MiniBusClaimCheckPayloadReference? ClaimCheck { get; set; }

    public Type? MessageType { get; set; }

    public object? DeserializedMessage { get; set; }

    public MiniBusReceivedMessageContext? HandlerContext { get; set; }

    public IMiniBusPersistenceSession? PersistenceSession { get; set; }

    public MiniBusInboxMessage? InboxMessage { get; set; }

    public MiniBusOutboxOperationCollector? OutboxCollector { get; set; }

    public IReadOnlyCollection<MiniBusOutboxOperation> OutboxOperations =>
        OutboxCollector?.Operations ?? Array.Empty<MiniBusOutboxOperation>();

    public RecoverabilityDecision? RecoverabilityDecision { get; set; }

    public MiniBusSettlementDecision SettlementDecision { get; set; } = MiniBusSettlementDecision.None();

    public string? AuditOutcome { get; set; }

    public string? SettlementOperation { get; set; }

    public string? SettlementOutcome { get; set; }

    public Type? LastHandlerType { get; set; }

    public Type? LastSagaType { get; set; }

    public string? LastSagaCorrelationId { get; set; }

    public Activity? ProcessingActivity { get; set; }

    public MiniBusProcessingMetricAttempt? ProcessingMetricAttempt { get; set; }

    public bool IsShortCircuited { get; private set; }

    public void ShortCircuit()
    {
        IsShortCircuited = true;
    }
}
