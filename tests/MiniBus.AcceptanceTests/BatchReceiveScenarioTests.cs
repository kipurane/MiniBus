namespace MiniBus.AcceptanceTests;

public sealed class BatchReceiveScenarioTests
{
    [Fact]
    public async Task BatchReceiving_RetriesPartialPassUntilMixedReceive()
    {
        var passes = 0;
        await BatchReceiveScenario.RequireMixedReceiveAsync(() => Task.FromResult(++passes == 2));
        Assert.Equal(2, passes);
    }

    [Fact]
    public async Task BatchReceiving_BoundsRepeatedPartialPasses()
    {
        var passes = 0;
        await Assert.ThrowsAsync<Xunit.Sdk.FailException>(() =>
            BatchReceiveScenario.RequireMixedReceiveAsync(() =>
            {
                passes++;
                return Task.FromResult(false);
            }));
        Assert.Equal(3, passes);
    }

    [Fact]
    public async Task BatchReceiving_PropagatesPassFailureWithoutRetry()
    {
        var passes = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            BatchReceiveScenario.RequireMixedReceiveAsync(() =>
            {
                passes++;
                throw new InvalidOperationException();
            }));
        Assert.Equal(1, passes);
    }
}
