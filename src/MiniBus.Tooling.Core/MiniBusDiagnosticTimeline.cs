namespace MiniBus.Tooling.Core;

public enum DiagnosticIdentity { Message, Correlation, Causation, Trace, Saga }

public sealed record MiniBusDiagnosticEvent(
    DateTimeOffset Timestamp,
    string EndpointName,
    string MessageId,
    string ProcessingOutcome,
    string? CorrelationId = null,
    string? CausationId = null,
    string? TraceId = null,
    string? SagaCorrelationId = null,
    int? RetryAttempt = null,
    int? DelayedRetryAttempt = null,
    int? SqlClaimCount = null,
    MiniBusOutboxStatus? SqlStatus = null);

public sealed record MiniBusDiagnosticTimeline(
    IReadOnlyList<MiniBusDiagnosticEvent> Events,
    IReadOnlyList<string> Gaps)
{
    public static MiniBusDiagnosticTimeline Find(
        IReadOnlyList<MiniBusDiagnosticEvent> events, DiagnosticIdentity identity, string value)
    {
        // Keep namespaces separate except for the explicit parent-message edge.
        var index = new Dictionary<(DiagnosticIdentity, string), List<int>>();
        var pending = new Queue<int>();
        for (var i = 0; i < events.Count; i++)
        {
            foreach (var (kind, id) in Keys(events[i]))
            {
                if (kind == identity && id == value)
                {
                    pending.Enqueue(i);
                }
                var key = Edge(kind, id);
                if (!index.TryGetValue(key, out var matches))
                {
                    index[key] = matches = [];
                }
                matches.Add(i);
            }
        }

        var seen = new HashSet<int>();
        while (pending.TryDequeue(out var position))
        {
            if (!seen.Add(position)) continue;
            foreach (var (kind, id) in Keys(events[position]))
            {
                if (index.Remove(Edge(kind, id), out var matches))
                {
                    foreach (var match in matches) pending.Enqueue(match);
                }
            }
        }

        var selected = events.Where((_, i) => seen.Contains(i)).OrderBy(e => e.Timestamp).ToArray();
        return new(selected, FindGaps(selected).ToArray());
    }

    private static (DiagnosticIdentity, string) Edge(DiagnosticIdentity kind, string id) =>
        (kind == DiagnosticIdentity.Causation ? DiagnosticIdentity.Message : kind, id);

    private static IEnumerable<(DiagnosticIdentity, string)> Keys(MiniBusDiagnosticEvent item)
    {
        yield return (DiagnosticIdentity.Message, item.MessageId);
        if (item.CausationId is { } parent) yield return (DiagnosticIdentity.Causation, parent);
        if (item.CorrelationId is { } correlation) yield return (DiagnosticIdentity.Correlation, correlation);
        if (item.TraceId is { } trace) yield return (DiagnosticIdentity.Trace, trace);
        if (item.SagaCorrelationId is { } saga) yield return (DiagnosticIdentity.Saga, saga);
    }

    private static IEnumerable<string> FindGaps(MiniBusDiagnosticEvent[] events)
    {
        if (events.Length == 0)
        {
            yield return "No matching evidence.";
            yield break;
        }

        var processed = events.Where(e => e.SqlClaimCount is null).ToArray();
        var ids = processed.Select(e => e.MessageId).ToHashSet();
        if (processed.Length == events.Length) yield return "No matching SQL outbox evidence.";
        if (events.Any(e => e.CausationId is { } parent && !ids.Contains(parent)))
            yield return "Parent processing missing.";
        if (events.Any(e => e.ProcessingOutcome == "sql-dispatched" && !ids.Contains(e.MessageId)))
            yield return "Consumer processing missing after SQL dispatch.";
        if (events.Any(e => e.SqlStatus is not null and not MiniBusOutboxStatus.Dispatched))
            yield return "SQL dispatch unconfirmed.";
        if (events.Any(e => e.SqlClaimCount > 1))
            yield return "Earlier SQL claims are not individually recorded.";
        if (processed.Any(e => e.TraceId is null)) yield return "Trace context missing.";
        if (processed.GroupBy(e => (e.EndpointName, e.MessageId)).Any(group =>
                group.Last().ProcessingOutcome is "started" or "retried" or "delayed-retry-scheduled"
                    or "handler-invoked" or "saga-invoked" or "saga-completed" or "outbox-committed"))
            yield return "Final processing outcome missing.";
    }
}
