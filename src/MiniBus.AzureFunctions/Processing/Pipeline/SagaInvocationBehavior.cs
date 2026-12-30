using MiniBus.Core.Contracts;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Sagas;

namespace MiniBus.AzureFunctions.Processing.Pipeline;

internal sealed class UnhandledCommandException(Type type)
    : InvalidOperationException($"No MiniBus handler or enabled saga consumes command '{type.FullName}'."), IMiniBusPermanentFailure;

internal sealed class SagaInvocationBehavior : IMiniBusProcessingBehavior
{
    private readonly IServiceProvider _serviceProvider;
    private readonly MiniBusProcessingDiagnostics _diagnostics;
    private readonly SagaInvoker? _sagaInvoker;

    public SagaInvocationBehavior(
        IServiceProvider serviceProvider,
        MiniBusProcessingDiagnostics diagnostics,
        SagaInvoker? sagaInvoker)
    {
        _serviceProvider = serviceProvider;
        _diagnostics = diagnostics;
        _sagaInvoker = sagaInvoker;
    }

    public async Task InvokeAsync(
        MiniBusProcessingContext context,
        MiniBusProcessingDelegate next,
        CancellationToken cancellationToken)
    {
        if (context.DeserializedMessage is ICommand command && context.LastHandlerType is null
            && (!context.Options.EnableSagas || _sagaInvoker?.HasMapping(command.GetType()) == false))
        {
            throw new UnhandledCommandException(command.GetType());
        }

        if (!context.Options.EnableSagas)
        {
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_sagaInvoker is null)
        {
            throw new InvalidOperationException("MiniBus saga processing is enabled, but SagaInvoker is not configured. Register SagaRegistry, ISagaPersistence, and SagaInvoker, or set MiniBusProcessorOptions.EnableSagas to false.");
        }

        if (context.DeserializedMessage is null)
        {
            throw new InvalidOperationException("MiniBus message must be deserialized before saga invocation.");
        }

        if (context.HandlerContext is null)
        {
            throw new InvalidOperationException("MiniBus handler context must be created before saga invocation.");
        }

        var sessionSagaPersistence = context.PersistenceSession as ISagaPersistence;
        await _sagaInvoker
            .InvokeAsync(
                context.DeserializedMessage,
                context.HandlerContext,
                _serviceProvider,
                cancellationToken,
                sagaInvoked: null,
                (sagaType, _, invoke) => _diagnostics.ObserveSagaInvocationAsync(context, sagaType, invoke),
                sessionSagaPersistence,
                requireInvocationPersistence: context.PersistenceSession is not null)
            .ConfigureAwait(false);

        await next(context, cancellationToken).ConfigureAwait(false);
    }
}
