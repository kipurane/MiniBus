using MiniBus.Tooling.Core;
using Xunit;

namespace MiniBus.Tooling.Core.Tests;

public sealed class SagaDiagnosisTests
{
    [Theory]
    [InlineData(59, 9, false, false, "within-limits")]
    [InlineData(60, 9, true, false, "overdue")]
    [InlineData(59, 10, false, true, "overdue")]
    [InlineData(61, 11, true, true, "overdue")]
    [InlineData(1, 2, null, null, "unknown")]
    [InlineData(1, -1, null, null, "unknown")]
    public void Assess_UsesBothThresholdsAndRejectsClockSkew(
        int age, int idle, bool? ageExceeded, bool? idleExceeded, string assessment)
    {
        var now = DateTimeOffset.UtcNow;
        var saga = new MiniBusSagaRecord(Guid.NewGuid(), "Order", "flow", now.AddMinutes(-age),
            now.AddMinutes(-idle), false, null, "1", MiniBusSagaStatus.Active);
        var result = MiniBusSagaDiagnosis.Assess(saga, new("Order", 60, 10), now);
        Assert.Equal(assessment, result.Assessment);
        Assert.Equal(ageExceeded, result.AgeExceeded);
        Assert.Equal(idleExceeded, result.IdleExceeded);
        Assert.Equal("unknown", MiniBusSagaDiagnosis.Assess(saga, null, now).Assessment);
    }
}
