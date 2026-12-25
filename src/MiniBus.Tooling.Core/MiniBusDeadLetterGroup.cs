namespace MiniBus.Tooling.Core;

public sealed record MiniBusDeadLetterSample(long SequenceNumber, int? DeliveryCount, string? TraceId);

public sealed record MiniBusDeadLetterGroup(
    DeadLetterCategory Reason,
    string? MessageType,
    int Count,
    DateTimeOffset? FirstEnqueuedUtc,
    DateTimeOffset? LastEnqueuedUtc,
    IReadOnlyDictionary<DateTimeOffset, int> EnqueuedByHourUtc,
    int? MinDeliveryCount,
    int? MaxDeliveryCount,
    int KnownDeliveryCounts,
    IReadOnlyList<MiniBusDeadLetterSample> Samples)
{
    public int MissingEnqueueCount => Count - EnqueuedByHourUtc.Values.Sum();

    private static bool ValidTrace(string? id) =>
        id is { Length: 32 } && id.All(Uri.IsHexDigit) && id.Any(c => c != '0');

    public static IEnumerable<MiniBusDeadLetterGroup> FromEndpointSample(IEnumerable<MiniBusDeadLetterMessage> messages)
    {
        foreach (var group in messages.GroupBy(m => (m.Category, m.MessageIdentity)).OrderByDescending(g => g.Count()))
        {
            var times = group.Where(m => m.EnqueuedUtc != default)
                .Select(m => m.EnqueuedUtc.ToUniversalTime()).Order().ToArray();
            var hours = times.CountBy(t => new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, 0, 0, TimeSpan.Zero))
                .ToDictionary();
            var samples = group.OrderByDescending(m => ValidTrace(m.TraceId)).ThenByDescending(m => m.EnqueuedUtc)
                .Take(3).Select(m => new MiniBusDeadLetterSample(m.SequenceNumber, m.DeliveryCount,
                    ValidTrace(m.TraceId) ? m.TraceId : null)).ToArray();

            yield return new(group.Key.Category, group.Key.MessageIdentity, group.Count(),
                times.Length == 0 ? null : times[0], times.Length == 0 ? null : times[^1], hours,
                group.Min(m => m.DeliveryCount), group.Max(m => m.DeliveryCount),
                group.Count(m => m.DeliveryCount.HasValue), samples);
        }
    }
}
