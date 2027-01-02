using System.Text.Json;

namespace MiniBus.Tooling.Core;

public sealed record DispatchHealth(string EndpointName, long Backlog, DateTimeOffset? LastDispatchUtc,
    long Retries, string? RetryMessageId, long Quarantined, string? QuarantinedMessageId)
{
    public string? BacklogMessageId { get; init; }
    public long? ExpiredClaims { get; init; }
    public string? ExpiredMessageId { get; init; }
    public double? OldestEligibleSeconds { get; init; }
    public long? IntervalDispatches { get; init; }
}

public sealed record SqlHealth(DateTimeOffset ObservedUtc, IReadOnlyList<DispatchHealth> Endpoints,
    long OverdueSagas, string? OverdueCorrelationId)
{
    public double? IntervalSeconds { get; init; }
}

public sealed record BrokerHealth(DateTimeOffset ObservedUtc, IReadOnlyList<MiniBusBrokerEntity> Entities)
{
    public bool IsTruncated { get; init; }
}

public sealed record ProcessingEndpoint(string EndpointName, long? Failures, string? FailedMessageId,
    long? Retries, string? RetryMessageId);

public sealed record ProcessingHealth(DateTimeOffset ObservedUtc, IReadOnlyList<ProcessingEndpoint> Endpoints)
{
    // Evaluate at report time, after other providers have finished. Ignore exporter flags.
    public bool IsStale => ObservedUtc < DateTimeOffset.UtcNow.AddMinutes(-5);
}

public sealed record MiniBusHealth(SqlHealth? Sql, BrokerHealth? Broker, ProcessingHealth? Processing)
{
    public static async Task<MiniBusHealth> ReadAsync(
        Func<CancellationToken, Task<SqlHealth?>> readSql,
        Func<IMiniBusBrokerInventoryReader?> inventory,
        string? processingFile,
        CancellationToken cancellationToken = default)
    {
        var sql = ObserveAsync(() => readSql(cancellationToken), cancellationToken);
        var broker = ObserveAsync(async () =>
        {
            var reader = inventory();
            if (reader is null) return null;

            var observed = DateTimeOffset.UtcNow;
            const int maximumTopics = 20;
            const int limit = BrokerInventoryPage.MaximumEntities;
            var queues = await reader.ListQueuesAsync(cancellationToken).ConfigureAwait(false);
            var entities = queues.Take(limit).ToList();
            var topics = await reader.ListTopicsAsync(cancellationToken).ConfigureAwait(false);
            var truncated = queues is BrokerInventoryPage { IsTruncated: true } || queues.Count > limit
                || topics is BrokerInventoryPage { IsTruncated: true } || topics.Count > maximumTopics;
            foreach (var topic in topics.Take(maximumTopics))
            {
                if (entities.Count == limit)
                {
                    truncated = true;
                    break;
                }

                var subscriptions = await reader.ListSubscriptionsAsync(topic.Name, cancellationToken).ConfigureAwait(false);
                var remaining = limit - entities.Count;
                truncated |= subscriptions is BrokerInventoryPage { IsTruncated: true } || subscriptions.Count > remaining;
                entities.AddRange(subscriptions.Take(remaining));
            }

            return new BrokerHealth(observed, entities) { IsTruncated = truncated };
        }, cancellationToken);
        var processing = await ObserveAsync(() => string.IsNullOrWhiteSpace(processingFile)
            ? Task.FromResult<ProcessingHealth?>(null)
            : ReadProcessingAsync(processingFile, cancellationToken), cancellationToken).ConfigureAwait(false);

        return new(await sql.ConfigureAwait(false), await broker.ConfigureAwait(false), processing);
    }

    public static async Task<ProcessingHealth?> ReadProcessingAsync(string processingFile,
        CancellationToken cancellationToken = default)
    {
        await using var file = File.OpenRead(processingFile);
        var data = await JsonSerializer.DeserializeAsync<ProcessingHealth>(
            file, JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false);
        if (data?.Endpoints is null || data.ObservedUtc == default || data.ObservedUtc > DateTimeOffset.UtcNow
            || data.Endpoints.Any(row => row is null || string.IsNullOrWhiteSpace(row.EndpointName)
                || row.Failures < 0 || row.Retries < 0
                || row.Failures > 0 && string.IsNullOrWhiteSpace(row.FailedMessageId)
                || row.Retries > 0 && string.IsNullOrWhiteSpace(row.RetryMessageId))
            || data.Endpoints.DistinctBy(row => row.EndpointName).Count() != data.Endpoints.Count)
        {
            return null;
        }

        return data;
    }

    private static async Task<T?> ObserveAsync<T>(Func<Task<T?>> read, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // Provider exceptions may contain credentials. Other sources remain independently useful.
            return null;
        }
    }
}
