using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MiniBus.AzureFunctions.Processing.Pipeline;
using MiniBus.AzureFunctions.Settlement;
using MiniBus.Core.Auditing;
using MiniBus.Core.Handlers;
using MiniBus.Core.Persistence;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;
using MiniBus.Core.Identity;

namespace MiniBus.AzureFunctions.Processing;

public sealed class MiniBusProcessor
{
    public const string DeadLetterReason = "MiniBus processing failed";

    private static readonly ReceivedMessageHeadersBehavior ReceivedMessageHeadersBehavior = new();
    private static readonly MiniBusProcessingDelegate NoopProcessingDelegate = static (_, _) => Task.CompletedTask;

    private readonly MiniBusProcessorOptions _options;
    private readonly IServiceProvider _serviceProvider;
    private readonly RecoverabilityDecisionMaker _recoverabilityDecisionMaker;
    private readonly MiniBusProcessingPipeline _pipeline;
    private readonly DelayedRetryScheduler _delayedRetryScheduler;
    private readonly MiniBusProcessingDiagnostics _diagnostics;

    public MiniBusProcessor(
        IMessageSerializer serializer,
        MessageHandlerInvoker handlerInvoker,
        IServiceProvider serviceProvider,
        MiniBusProcessorOptions? options = null,
        RecoverabilityDecisionMaker? recoverabilityDecisionMaker = null,
        SagaInvoker? sagaInvoker = null)
    {
        ArgumentNullException.ThrowIfNull(serializer);
        ArgumentNullException.ThrowIfNull(handlerInvoker);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        _options = options ?? new MiniBusProcessorOptions();
        _serviceProvider = serviceProvider;
        _recoverabilityDecisionMaker = recoverabilityDecisionMaker ?? new RecoverabilityDecisionMaker();
        _diagnostics = new MiniBusProcessingDiagnostics(serviceProvider.GetService<ILoggerFactory>());
        _pipeline = CreatePipeline(
            serializer,
            handlerInvoker,
            serviceProvider,
            _diagnostics,
            _options.MessageIdentities,
            sagaInvoker);
        _delayedRetryScheduler = new DelayedRetryScheduler(serviceProvider);
    }

    public Task ProcessAsync(
        ServiceBusReceivedMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var context = new MiniBusProcessingContext(message, _options);
        return ProcessAsync(context, cancellationToken);
    }

    public Task ProcessAsync(
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions actions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return ProcessAsync(message, new ServiceBusMessageActionsAdapter(actions), cancellationToken);
    }

    public async Task ProcessAsync(
        ServiceBusReceivedMessage message,
        IMiniBusMessageActions actions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(actions);

        await ProcessAsync(new MiniBusProcessingContext(message, _options, actions), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task ProcessAsync(MiniBusProcessingContext context, CancellationToken cancellationToken)
    {
        await LoadReceivedMessageHeadersAsync(context, cancellationToken).ConfigureAwait(false);

        while (true)
        {
            using var processingScope = _diagnostics.BeginAttempt(context);
            try
            {
                var decision = await InvokePipelineAsync(context, cancellationToken).ConfigureAwait(false);
                if (decision is { Kind: RecoverabilityDecisionKind.ImmediateRetry })
                {
                    _diagnostics.ProcessingRetried(context, decision.Exception);
                    context = new MiniBusProcessingContext(context.Message, _options, context.Actions)
                    {
                        Headers = decision.Headers,
                        RecoverabilityDecision = decision
                    };
                    continue;
                }

                await FinishAttemptAsync(context, decision, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (IsNotCallerRequestedCancellation(exception, cancellationToken))
            {
                _diagnostics.ProcessingFailed(context, exception);
                throw;
            }
        }
    }

    private async Task<RecoverabilityDecision?> InvokePipelineAsync(
        MiniBusProcessingContext context,
        CancellationToken cancellationToken)
    {
        // Only pipeline failures can repeat business work. Settlement may have succeeded at the broker.
        try
        {
            await _pipeline.InvokeAsync(context, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (context.Actions is not null &&
                                          IsRecoverableProcessingException(exception, cancellationToken))
        {
            var decision = _recoverabilityDecisionMaker.Decide(
                context.Headers, _options.Recoverability, exception, context.Message.MessageId);
            context.Headers = decision.Headers;
            context.RecoverabilityDecision = decision;
            if (decision.Kind == RecoverabilityDecisionKind.Propagate)
            {
                throw;
            }

            return decision;
        }
    }

    private async Task FinishAttemptAsync(
        MiniBusProcessingContext context,
        RecoverabilityDecision? decision,
        CancellationToken cancellationToken)
    {
        MiniBusAuditProcessingOutcome outcome;
        switch (decision?.Kind)
        {
            case RecoverabilityDecisionKind.DelayedRetry:
                context.SettlementDecision = MiniBusSettlementDecision.DelayedRetry();
                await _delayedRetryScheduler.ScheduleAsync(context, decision, cancellationToken).ConfigureAwait(false);
                _diagnostics.CountScheduledRetry(context);
                context.SettlementDecision = MiniBusSettlementDecision.Complete();
                outcome = MiniBusAuditProcessingOutcome.DelayedRetryScheduled;
                break;
            case RecoverabilityDecisionKind.DeadLetter:
                context.SettlementDecision = MiniBusSettlementDecision.DeadLetter(
                    decision.DeadLetterReason ?? RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason,
                    decision.DeadLetterDescription);
                outcome = MiniBusAuditProcessingOutcome.DeadLettered;
                break;
            case null:
                if (context.Actions is not null)
                {
                    context.SettlementDecision = MiniBusSettlementDecision.Complete();
                }

                outcome = context.IsShortCircuited
                    ? MiniBusAuditProcessingOutcome.SkippedDuplicate
                    : MiniBusAuditProcessingOutcome.Completed;
                break;
            default:
                throw new InvalidOperationException($"Unexpected recovery decision: {decision.Kind}.");
        }

        await AuditAsync(context, outcome, cancellationToken).ConfigureAwait(false);
        await ApplySettlementAsync(context, cancellationToken).ConfigureAwait(false);

        switch (outcome)
        {
            case MiniBusAuditProcessingOutcome.DelayedRetryScheduled:
                _diagnostics.ProcessingDelayedRetryScheduled(context);
                break;
            case MiniBusAuditProcessingOutcome.DeadLettered:
                _diagnostics.ProcessingDeadLettered(
                    context, context.SettlementDecision.DeadLetterReason, context.SettlementDecision.DeadLetterDescription);
                break;
            default:
                _diagnostics.ProcessingSucceeded(context);
                break;
        }
    }

    private static MiniBusProcessingPipeline CreatePipeline(
        IMessageSerializer serializer,
        MessageHandlerInvoker handlerInvoker,
        IServiceProvider serviceProvider,
        MiniBusProcessingDiagnostics diagnostics,
        MiniBusMessageIdentityRegistry messageIdentities,
        SagaInvoker? sagaInvoker)
    {
        return new MiniBusProcessingPipeline(new IMiniBusProcessingBehavior[]
        {
            new PersistenceBehavior(serviceProvider, diagnostics),
            new MessageTypeResolutionBehavior(messageIdentities),
            new ClaimCheckPayloadResolutionBehavior(serviceProvider),
            new MessageDeserializationBehavior(serializer),
            new HandlerContextBehavior(serviceProvider),
            new HandlerInvocationBehavior(handlerInvoker, diagnostics, serviceProvider),
            new SagaInvocationBehavior(serviceProvider, diagnostics, sagaInvoker)
        });
    }

    private static Task LoadReceivedMessageHeadersAsync(
        MiniBusProcessingContext context,
        CancellationToken cancellationToken)
    {
        // Header loading happens before processing begins so the initial scope and start log include message metadata
        // consistently for settlement and no-settlement processing paths.
        return ReceivedMessageHeadersBehavior.InvokeAsync(context, NoopProcessingDelegate, cancellationToken);
    }

    private async Task ApplySettlementAsync(
        MiniBusProcessingContext context,
        CancellationToken cancellationToken)
    {
        if (context.Actions is null)
        {
            return;
        }

        var settlement = context.SettlementDecision;
        try
        {
            switch (settlement.Kind)
            {
                case MiniBusSettlementDecisionKind.Complete:
                    await context.Actions.CompleteMessageAsync(context.Message, cancellationToken).ConfigureAwait(false);
                    break;
                case MiniBusSettlementDecisionKind.DeadLetter:
                    await context.Actions.DeadLetterMessageAsync(
                            context.Message,
                            settlement.DeadLetterReason ?? RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason,
                            settlement.DeadLetterDescription,
                            cancellationToken)
                        .ConfigureAwait(false);
                    break;
                default:
                    return;
            }
        }
        catch (Exception exception) when (IsNotCallerRequestedCancellation(exception, cancellationToken))
        {
            _diagnostics.SettlementFinished(context, succeeded: false);
            throw;
        }

        _diagnostics.SettlementFinished(context, succeeded: true);
    }

    private async Task AuditAsync(
        MiniBusProcessingContext context,
        MiniBusAuditProcessingOutcome outcome,
        CancellationToken cancellationToken)
    {
        var auditWriter = _serviceProvider.GetService<IMiniBusAuditWriter>();
        if (auditWriter is null)
        {
            return;
        }

        try
        {
            context.Options.Audit.Validate();
            var record = MiniBusAuditRecordFactory.Create(
                context,
                outcome,
                context.Options.Audit.AuditIdFactory(),
                context.Options.Audit.UtcNowProvider(),
                context.SettlementDecision.DeadLetterReason,
                context.SettlementDecision.DeadLetterDescription);

            await auditWriter.WriteAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsNotCallerRequestedCancellation(exception, cancellationToken))
        {
            _diagnostics.AuditFinished(context, succeeded: false);
            throw new MiniBusAuditWriteException("MiniBus audit write failed.", exception);
        }

        _diagnostics.AuditFinished(context, succeeded: true);
    }

    private static bool IsNotCallerRequestedCancellation(
        Exception exception,
        CancellationToken cancellationToken)
    {
        return exception is not OperationCanceledException
               || !cancellationToken.IsCancellationRequested;
    }

    private static bool IsRecoverableProcessingException(
        Exception exception,
        CancellationToken cancellationToken)
    {
        return exception is not MiniBusPersistenceCommitException
               && exception is not MiniBusAuditWriteException
               && IsNotCallerRequestedCancellation(exception, cancellationToken);
    }
}
