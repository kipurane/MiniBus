using MiniBus.HostedDelivery;

namespace MiniBus.AzureServiceBus.Tests;

public class HostedDeliveryTests
{
    private static string[] Arguments() =>
        ["--measure", "flex", "outbox", "fault", "4", "shared", "65536", "20", "100", "blob", "unknown"];

    [Fact]
    public void Parse_RequiresOptInAndBoundedCases()
    {
        var args = Arguments();
        Assert.Throws<ArgumentException>(() => Scenario.Parse(null, args));
        Assert.Throws<ArgumentException>(() => Scenario.Parse("true", args));
        for (var i = 0; i < args.Length - 1; i++)
        {
            var invalid = Arguments();
            invalid[i] = "999999";
            Assert.Throws<ArgumentException>(() => Scenario.Parse("isolated", invalid));
        }
        args[3] = "cold";
        Assert.Throws<ArgumentException>(() => Scenario.Parse("isolated", args));
        args[7] = "1";
        Assert.Equal(1, Scenario.Parse("isolated", args).Count);
    }

    [Fact]
    public void ValidateTarget_SeparatesLocalAndHostedResources()
    {
        const string local = "Endpoint=sb://localhost:5672;UseDevelopmentEmulator=true;";
        const string hosted = "Endpoint=sb://example.servicebus.windows.net;SharedAccessKeyName=UseDevelopmentEmulator=true;";
        const string database = "MiniBusBenchmark";
        const string queue = "minibus-benchmark";
        Scenario.ValidateTarget("local", local, database, "billing-queue");
        Scenario.ValidateTarget("flex", hosted, database, queue);
        Assert.Throws<InvalidOperationException>(() => Scenario.ValidateTarget("local", hosted, database, queue));
        Assert.Throws<InvalidOperationException>(() => Scenario.ValidateTarget("flex", local, database, "billing-queue"));
        Assert.Throws<InvalidOperationException>(() => Scenario.ValidateTarget("flex", hosted, "master", queue));
        Assert.Throws<InvalidOperationException>(() => Scenario.ValidateTarget("flex", hosted, database, "billing-queue"));
    }

    [Theory]
    [InlineData(null, "machine")]
    [InlineData("  ", "machine")]
    [InlineData("instance", "instance")]
    public void InstanceName_UsesMachineWhenHostIdentityUnavailable(string? instance, string expected)
    {
        Assert.Equal(expected, Scenario.InstanceName(instance, "machine"));
    }

    private static Receipt[] Receipts() => Enumerable.Range(0, 100)
        .Select(i => new Receipt(i, true, (i % 2).ToString(), 10, 5, 1, i + 1))
        .Append(new(1, false, "0", 2, 1, 1, 900)).ToArray();

    [Fact]
    public void Summarize_CountsUsefulEffectsAndIncludesLateDuplicateInDrain()
    {
        var scenario = Scenario.Parse("isolated", Arguments());
        Assert.Null(scenario.CostUsd);
        var summary = scenario.Summarize(Receipts(), 1000);
        Assert.Equal(new Summary(100, 101, 2, 50, 95, 99, 100, 1000, 1002, 501, 101), summary);
    }

    [Fact]
    public void Summarize_RejectsMissingUnexpectedAndRepeatedEffects()
    {
        var scenario = Scenario.Parse("isolated", Arguments());
        var receipts = Receipts();
        Assert.Throws<InvalidOperationException>(() => scenario.Summarize(receipts[..100], 1000));
        Assert.Throws<InvalidOperationException>(() => scenario.Summarize([.. receipts, receipts[0]], 1000));
        receipts[100] = receipts[1];
        Assert.Throws<InvalidOperationException>(() => scenario.Summarize(receipts, 1000));
        receipts[100] = receipts[2] with { Applied = false };
        Assert.Throws<InvalidOperationException>(() => scenario.Summarize(receipts, 1000));
    }

    [Fact]
    public void Summarize_SteadyTrafficUsesScheduledArrival()
    {
        var scenario = Scenario.Parse("isolated",
            ["--measure", "premium", "direct", "steady", "1", "unique", "1024", "1", "0", "inline", "1.25"]);
        Assert.Equal(1.25m, scenario.CostUsd);
        var summary = scenario.Summarize(Receipts().Take(100)
            .Select(r => r with { ObservedMs = 20 * r.Item + 10 }).ToArray(), 2000);
        Assert.Equal(10, summary.P99Ms);
        Assert.Equal(20, summary.DrainMs);
    }
}
