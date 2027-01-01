using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Cli;

internal sealed record Subscription(string Topic, string Name, Dictionary<string, string> SqlRules, bool RequiresSession = false);

internal sealed record Deployment(string[] Endpoints, Dictionary<string, string[]> Dispatchers,
    int MaxAttempts, int InitialRetrySeconds, int ScheduleSeconds,
    int? FailedOutboxRetentionSeconds, int PayloadRetentionSeconds, string[] Queues,
    Subscription[] Subscriptions, string? ClaimCheckContainer)
{
    public int? ReplaySeconds { get; init; }
    public int? InboxRetentionSeconds { get; init; }
    public Dictionary<string, bool?>? InboxEnabled { get; init; }
    public string[] SessionQueues { get; init; } = [];

    internal bool IsValid() =>
        Endpoints is { Length: > 0 } && ValidNames(Endpoints)
        && (InboxEnabled is null || InboxEnabled.Keys.All(Endpoints.Contains))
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
        foreach (var (index, endpoint) in Endpoints.Index())
        {
            var name = $"endpoints[{index}].inbox";
            yield return InboxEnabled?.GetValueOrDefault(endpoint) switch
            {
                true => new(name, "pass", "Declared enabled. Only retained logical IDs at this endpoint suppress repeat processing."),
                false => new(name, "warning", "Inbox disabled. Redelivery can repeat handler effects."),
                null => DeploymentCheck.Unavailable(name, "Declare inboxEnabled for this endpoint.")
            };
        }

        yield return (ReplaySeconds, InboxRetentionSeconds) switch
        {
            (<= 0, _) or (_, <= 0) => new("retention.inbox", "fail", "Use positive replaySeconds and inboxRetentionSeconds."),
            (null, _) or (_, null) => DeploymentCheck.Unavailable("retention.inbox", "Declare replaySeconds and inboxRetentionSeconds."),
            _ => DeploymentCheck.Evaluate("retention.inbox", InboxRetentionSeconds >= ReplaySeconds,
                $"Inbox retention ({InboxRetentionSeconds}s) must cover retries and manual recovery ({ReplaySeconds}s).")
        };
        yield return DeploymentCheck.Evaluate("retention.failedOutbox", FailedOutboxRetentionSeconds is null,
            "Remove failed retention until all cleanup jobs are upgraded. Older versions can delete retries and quarantined work.");
        if (ClaimCheckContainer is null) yield break;

        var retries = (long)MaxAttempts - 1;
        var units = (1L << (int)Math.Clamp(retries, 0, 6)) - 1 + Math.Max(0, retries - 6) * 64;
        var minimum = ScheduleSeconds + units * InitialRetrySeconds;
        if (ReplaySeconds is null && validRetry && ScheduleSeconds >= 0 && PayloadRetentionSeconds > minimum)
        {
            yield return DeploymentCheck.Unavailable("retention.payload", "Declare replaySeconds.");
            yield break;
        }
        yield return DeploymentCheck.Evaluate("retention.payload", validRetry && ScheduleSeconds >= 0 && ReplaySeconds > 0
            && PayloadRetentionSeconds >= minimum + ReplaySeconds,
            "Check retry settings and cover schedule, retry delays and replay in payload retention.");
    }
}
