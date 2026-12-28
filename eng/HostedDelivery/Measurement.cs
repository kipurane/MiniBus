using System.Globalization;
using Azure.Messaging.ServiceBus;

namespace MiniBus.HostedDelivery;

internal sealed record Scenario(string Plan, string Path, string Load, int Workers, string Keys,
    int PayloadBytes, int Batch, int DelayMs, bool Blob, decimal? CostUsd)
{
    public int Count => Load == "cold" ? 1 : 100;
    public int IntervalMs => Load == "steady" ? 20 : 0;
    public int Expected => Count + (Load == "fault" ? 1 : 0);

    public static Scenario Parse(string? consent, string[] args)
    {
        if (consent != "isolated" ||
            args is not ["--measure", "flex" or "premium" or "consumption" or "local",
                "direct" or "outbox", "cold" or "steady" or "burst" or "fault", "1" or "4",
                "shared" or "unique", "1024" or "65536", "1" or "20", "0" or "100", "inline" or "blob", _] ||
            (args[3] == "cold" && args[7] != "1"))
        {
            throw new ArgumentException("Expected isolated benchmark settings. See docs/hosted-delivery.md.");
        }
        decimal? cost = args[10] == "unknown" ? null :
            decimal.Parse(args[10], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        return new(args[1], args[2], args[3], int.Parse(args[4]), args[5], int.Parse(args[6]),
            int.Parse(args[7]), int.Parse(args[8]), args[9] == "blob", cost);
    }

    public static void ValidateTarget(string? plan, string broker, string database, string queue)
    {
        var properties = ServiceBusConnectionStringProperties.Parse(broker);
        var fields = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = broker };
        var emulator = fields.TryGetValue("UseDevelopmentEmulator", out var flag) && bool.Parse((string)flag);
        if ((emulator != properties.Endpoint.IsLoopback) || database != "MiniBusBenchmark" || queue != (emulator ? "billing-queue" : "minibus-benchmark") ||
            (plan != null && (plan == "local") != emulator))
        {
            throw new InvalidOperationException("Use a dedicated benchmark database and queue matching the plan.");
        }
    }

    public static string InstanceName(string? instance, string machine) =>
        string.IsNullOrWhiteSpace(instance) ? machine : instance;

    public Summary Summarize(IReadOnlyList<Receipt> receipts, double elapsedMs)
    {
        var groups = receipts.GroupBy(r => r.Item).OrderBy(g => g.Key).ToArray();
        if (receipts.Count != Expected || groups.Length != Count ||
            groups.Where((g, i) => g.Key != i || g.Count(r => r.Applied) != 1 ||
                g.Count() != (Load == "fault" && i == 1 ? 2 : 1)).Any())
        {
            throw new InvalidOperationException("Missing, repeated or unexpected settlement or effect.");
        }
        var latency = groups.Select(g => g.Min(r => r.ObservedMs) - g.Key * IntervalMs).Order().ToArray();
        double Rank(int p) => latency[(Count * p + 99) / 100 - 1];
        return new(Count, receipts.Count, receipts.Select(r => r.Instance).Distinct().Count(),
            Rank(50), Rank(95), Rank(99), Count * 1000 / elapsedMs, elapsedMs - (Count - 1) * IntervalMs,
            receipts.Sum(r => r.TransactionMs), receipts.Sum(r => r.SlotWaitMs), receipts.Sum(r => r.OpenMs));
    }
}

internal sealed record Receipt(int Item, bool Applied, string Instance, double TransactionMs,
    double SlotWaitMs, double OpenMs, double ObservedMs);

internal sealed record Summary(int Useful, int Settled, int Instances, double P50Ms, double P95Ms,
    double P99Ms, double PerSecond, double DrainMs, double TransactionMs, double SlotWaitMs, double OpenMs);
