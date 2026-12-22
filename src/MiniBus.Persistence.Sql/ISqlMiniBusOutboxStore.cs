using MiniBus.Core.Persistence;

namespace MiniBus.Persistence.Sql;

public interface ISqlMiniBusOutboxStore
{
    Task<IReadOnlyList<MiniBusOutboxStoredOperation>> ClaimPendingAsync(
        int batchSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the operation as dispatched only for the attempt returned by ClaimPendingAsync.
    /// Returns false if the claim is no longer current.
    /// </summary>
    Task<bool> TryMarkDispatchedAsync(
        Guid operationId,
        int attemptCount,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the operation as failed only for the attempt returned by ClaimPendingAsync.
    /// Returns false if the claim is no longer current.
    /// </summary>
    Task<bool> TryMarkFailedAsync(
        Guid operationId,
        int attemptCount,
        Exception exception,
        CancellationToken cancellationToken = default);

    /// <summary>Estimates the next cleanup batch without deleting or reserving rows.</summary>
    Task<SqlCleanupPreview> PreviewCleanupAsync(CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This store does not support cleanup preview.");

    Task<int> CleanupAsync(
        CancellationToken cancellationToken = default);
}
