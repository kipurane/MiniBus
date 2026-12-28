namespace MiniBus.Tooling.Core;

public interface IMiniBusDeadLetterRecoveryStatusReader
{
    Task<DeadLetterRecoveryStatus> GetStatusAsync(string recoveryId, CancellationToken cancellationToken = default);
}

public enum DeadLetterRecoveryStatus
{
    Unavailable,
    Missing,
    SendUnknown,
    Sent,
    CompletionUnknown,
    Completed
}
