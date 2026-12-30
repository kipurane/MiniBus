using MiniBus.Core.Persistence;
using MiniBus.Core.Recoverability;

namespace MiniBus.AzureFunctions.Processing.Pipeline;

internal sealed class PersistenceBehavior : IMiniBusProcessingBehavior
{
    private readonly IServiceProvider _serviceProvider;
    private readonly MiniBusProcessingDiagnostics _diagnostics;
    private readonly PersistenceMode _mode;

    public PersistenceBehavior(
        IServiceProvider serviceProvider,
        MiniBusProcessingDiagnostics diagnostics,
        PersistenceMode mode)
    {
        _serviceProvider = serviceProvider;
        _diagnostics = diagnostics;
        _mode = mode;
    }

    public async Task InvokeAsync(
        MiniBusProcessingContext context,
        MiniBusProcessingDelegate next,
        CancellationToken cancellationToken)
    {
        if (_mode == PersistenceMode.Disabled || GetPersistenceSessionFactory() is not { } persistenceSessionFactory)
        {
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        await using var session = await persistenceSessionFactory.CreateAsync(cancellationToken)
            .ConfigureAwait(false);
        context.PersistenceSession = session;
        context.InboxMessage = CreateInboxMessage(context);

        if (!await session.TryBeginAsync(context.InboxMessage, cancellationToken).ConfigureAwait(false))
        {
            context.ShortCircuit();
            return;
        }

        context.OutboxCollector = _mode == PersistenceMode.InboxAndOutbox
            ? new MiniBusOutboxOperationCollector(session)
            : null;

        using ((session as IMiniBusScopedPersistenceSession)?.BindToScope(_serviceProvider))
        {
            await next(context, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await session
                .CommitAsync(
                    context.InboxMessage,
                    context.OutboxOperations,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsNotCallerRequestedCancellation(exception, cancellationToken))
        {
            throw new MiniBusPersistenceCommitException("MiniBus persistence commit failed.", exception);
        }

        _diagnostics.OutboxCommitted(context);
    }

    private IMiniBusPersistenceSessionFactory? GetPersistenceSessionFactory()
    {
        return _serviceProvider.GetService(typeof(IMiniBusPersistenceSessionFactory)) as IMiniBusPersistenceSessionFactory;
    }

    private static bool IsNotCallerRequestedCancellation(
        Exception exception,
        CancellationToken cancellationToken)
    {
        return exception is not OperationCanceledException
               || !cancellationToken.IsCancellationRequested;
    }

    private static MiniBusInboxMessage CreateInboxMessage(MiniBusProcessingContext context)
    {
        return new MiniBusInboxMessage(
            context.Options.EndpointName,
            MiniBusOriginalMessageId.Resolve(context.Headers, context.Message.MessageId) ?? Guid.NewGuid().ToString("N"),
            context.Options.CreateDiagnosticHeaders(context.Headers),
            context.Options.Clock.GetUtcNow());
    }
}
