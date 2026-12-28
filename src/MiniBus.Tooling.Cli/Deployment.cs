using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Cli;

internal sealed record Subscription(string Topic, string Name, Dictionary<string, string> SqlRules, bool RequiresSession = false);

internal sealed record Deployment(string[] Endpoints, Dictionary<string, string[]> Dispatchers,
    int MaxAttempts, int InitialRetrySeconds, int ReplaySeconds, int ScheduleSeconds,
    int InboxRetentionSeconds, int? FailedOutboxRetentionSeconds, int PayloadRetentionSeconds, string[] Queues,
    Subscription[] Subscriptions, string? ClaimCheckContainer)
{
    public string[] SessionQueues { get; init; } = [];

    internal bool IsValid() =>
        Endpoints is { Length: > 0 } && ValidNames(Endpoints)
        && Dispatchers is not null && Dispatchers.All(d => !string.IsNullOrWhiteSpace(d.Key)
            && d.Value is not null && ValidNames(d.Value))
        && Queues is not null && ValidNames(Queues) && Subscriptions is not null
        && SessionQueues is not null && ValidNames(SessionQueues)
        && SessionQueues.All(queue => Queues.Contains(queue, StringComparer.OrdinalIgnoreCase))
        && Queues.Length + Subscriptions.Length > 0
        && Subscriptions.All(s => s is not null && !string.IsNullOrWhiteSpace(s.Name)
            && !string.IsNullOrWhiteSpace(s.Topic) && s.SqlRules is { Count: > 0 }
            && s.SqlRules.All(r => !string.IsNullOrWhiteSpace(r.Key) && !string.IsNullOrWhiteSpace(r.Value)))
        && (ClaimCheckContainer is null || !string.IsNullOrWhiteSpace(ClaimCheckContainer));

    private static bool ValidNames(string[] names) =>
        !names.Any(string.IsNullOrWhiteSpace) && names.Distinct().Count() == names.Length;

    internal IEnumerable<DeploymentCheck> Evaluate()
    {
        var owned = Dispatchers.Values.SelectMany(names => names).ToArray();
        yield return DeploymentCheck.Evaluate("dispatchers", owned.Order(StringComparer.Ordinal).SequenceEqual(Endpoints.Order(StringComparer.Ordinal)),
            "Assign each endpoint to exactly one logical dispatcher and remove undeclared assignments.");

        // SqlMiniBusOutboxStore caps backoff at six doublings before quarantine.
        var validRetry = MaxAttempts > 0 && InitialRetrySeconds is > 0 and <= (int.MaxValue >> 6);
        yield return DeploymentCheck.Evaluate("retry", validRetry, "Check maxAttempts and initialRetrySeconds.");
        yield return DeploymentCheck.Evaluate("retention.inbox", ReplaySeconds > 0 && InboxRetentionSeconds >= ReplaySeconds,
            "Inbox retention must cover the positive replay window.");
        yield return DeploymentCheck.Evaluate("retention.failedOutbox", FailedOutboxRetentionSeconds is null,
            "Remove failed retention until all cleanup jobs are upgraded. Older versions can delete retries and quarantined work.");
        if (ClaimCheckContainer is null) yield break;

        var retries = (long)MaxAttempts - 1;
        var units = (1L << (int)Math.Clamp(retries, 0, 6)) - 1 + Math.Max(0, retries - 6) * 64;
        yield return DeploymentCheck.Evaluate("retention.payload", validRetry && ScheduleSeconds >= 0 && ReplaySeconds > 0
            && PayloadRetentionSeconds >= ScheduleSeconds + (long)ReplaySeconds + units * InitialRetrySeconds,
            "Check retry settings and cover schedule, retry delays and replay in payload retention.");
    }
}
