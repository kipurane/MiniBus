namespace MiniBus.Core.Recoverability;

public sealed class MiniBusRecoverabilityOptions
{
    public int ImmediateRetries { get; set; }

    public ImmediateRetryBudget? ImmediateRetryBudget { get; set; }

    public bool RedactExceptionMessages { get; set; }

    public IList<TimeSpan> DelayedRetries { get; } = new List<TimeSpan>();

    public bool DeadLetterAfterRetriesExhausted { get; set; } = true;
}
