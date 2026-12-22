using System.Text.Json;

namespace MiniBus.Tooling.Core;

public sealed record DispatchHealth(string EndpointName, long Backlog, DateTimeOffset? LastDispatchUtc,
    long Retries, string? RetryMessageId, long Quarantined, string? QuarantinedMessageId);

public sealed record SqlHealth(DateTimeOffset ObservedUtc, IReadOnlyList<DispatchHealth> Endpoints,
    long OverdueSagas, string? OverdueCorrelationId);

public sealed record BrokerHealth(DateTimeOffset ObservedUtc, IReadOnlyList<MiniBusBrokerEntity> Entities);

public sealed record ProcessingEndpoint(string EndpointName, long? Failures, string? FailedMessageId,
    long? Retries, string? RetryMessageId);

public sealed record ProcessingHealth(DateTimeOffset ObservedUtc, IReadOnlyList<ProcessingEndpoint> Endpoints);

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
            var entities = new List<MiniBusBrokerEntity>(await reader.ListQueuesAsync(cancellationToken).ConfigureAwait(false));
            foreach (var topic in await reader.ListTopicsAsync(cancellationToken).ConfigureAwait(false))
            {
                entities.AddRange(await reader.ListSubscriptionsAsync(topic.Name, cancellationToken).ConfigureAwait(false));
            }

            return new BrokerHealth(observed, entities);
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
