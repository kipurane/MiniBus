using MiniBus.Core.Recoverability;
using Xunit;

namespace MiniBus.Core.Tests;

public sealed class RecoverabilityDecisionMakerTests
{
    [Fact]
    public void Decide_SharesImmediateRetryBudgetAcrossConcurrentDeliveriesAndRenewsIt()
    {
        var clock = new TestClock();
        var options = new MiniBusRecoverabilityOptions
        {
            ImmediateRetries = 5,
            ImmediateRetryBudget = new ImmediateRetryBudget(3, TimeSpan.FromMinutes(1), clock)
        };
        options.DelayedRetries.Add(TimeSpan.FromMinutes(2));
        var maker = new RecoverabilityDecisionMaker();
        var headers = new Dictionary<string, string>();
        RecoverabilityDecision Decide(int id) => maker.Decide(headers, options, new TimeoutException(), id.ToString());

        var permanent = maker.Decide(headers, options, new PermanentException(), "bad");
        Assert.Equal(RecoverabilityDecisionMaker.PermanentFailureDeadLetterReason, permanent.DeadLetterReason);

        var results = new RecoverabilityDecision[32];
        Parallel.For(0, results.Length, i => results[i] = Decide(i));
        Assert.Equal(3, results.Count(d => d.Kind == RecoverabilityDecisionKind.ImmediateRetry));
        Assert.Equal(29, results.Count(d => d.Kind == RecoverabilityDecisionKind.DelayedRetry));
        clock.Now = TimeSpan.FromSeconds(59);
        Assert.Equal(RecoverabilityDecisionKind.DelayedRetry, Decide(33).Kind);
        clock.Now = TimeSpan.FromMinutes(1);
        Assert.Equal(RecoverabilityDecisionKind.ImmediateRetry, Decide(34).Kind);
    }

    [Fact]
    public void Decide_InvalidAttemptsCannotExtendRetriesOrIndexOutsideDelayList()
    {
        var options = new MiniBusRecoverabilityOptions { ImmediateRetries = 1 };
        options.DelayedRetries.Add(TimeSpan.FromSeconds(1));
        var headers = new Dictionary<string, string> { [MiniBusRecoverabilityHeaderNames.DelayedAttempt] = "-1" };
        var maker = new RecoverabilityDecisionMaker();

        Assert.Equal(RecoverabilityDecisionKind.DeadLetter, maker.Decide(headers, options, new Exception(), "id").Kind);
        options.DeadLetterAfterRetriesExhausted = false;
        var error = new TimeoutException("private");
        var decision = maker.Decide(headers, options, error, "id");
        Assert.Equal(RecoverabilityDecisionKind.Propagate, decision.Kind);
        Assert.Same(error, decision.Exception);
    }

    private sealed class PermanentException : Exception, IMiniBusPermanentFailure;

    private sealed class TestClock : TimeProvider
    {
        public TimeSpan Now { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
    }
}
