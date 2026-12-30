namespace MiniBus.Core.Persistence;

public interface IMiniBusPersistenceSession : IAsyncDisposable
{
    Task<bool> TryBeginAsync(
        MiniBusInboxMessage message,
        CancellationToken cancellationToken = default);

    Task<bool> IsProcessedAsync(
        MiniBusInboxMessage message,
        CancellationToken cancellationToken = default);

    /// <summary>Capture one outgoing operation for this session before the handler can mutate it.
    /// Providers that defer serialization may override this to freeze the payload for CommitAsync.</summary>
    MiniBusOutboxOperation Capture(MiniBusOutboxOperation operation) => operation;

    Task CommitAsync(
        MiniBusInboxMessage message,
        IReadOnlyCollection<MiniBusOutboxOperation> outboxOperations,
        CancellationToken cancellationToken = default);
}
