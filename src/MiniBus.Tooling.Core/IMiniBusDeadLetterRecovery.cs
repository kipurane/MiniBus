namespace MiniBus.Tooling.Core;

public interface IMiniBusDeadLetterRecovery
{
    Task<DeadLetterPreview?> PreviewAsync(CancellationToken cancellationToken = default);

    Task ResubmitAsync(DeadLetterPreview preview, string reason, bool confirmed,
        CancellationToken cancellationToken = default);
}

public sealed record DeadLetterPreview(
    string Namespace, string Entity, string? Topic, long SequenceNumber, DateTimeOffset EnqueuedAt,
    string Destination, string RecoveryId, DateTimeOffset ExpiresAt);
