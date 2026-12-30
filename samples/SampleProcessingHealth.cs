using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MiniBus.Samples;

internal sealed class SampleProcessingHealth(string directory, string endpoint, TimeSpan? interval = null)
    : BackgroundService, ILoggerProvider, ILogger
{
    private sealed record Row(string EndpointName, long? Failures = null, string? FailedMessageId = null,
        long? Retries = null, string? RetryMessageId = null);
    private sealed record Snapshot(DateTimeOffset ObservedUtc, Row[] Endpoints);

    private readonly Lock gate = new();
    private long failures;
    private long retries;
    private string? failedId;
    private string? retryId;

    public static void Register(IServiceCollection services, string? directory, string endpoint)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        var exporter = new SampleProcessingHealth(directory, endpoint);
        services.AddLogging(logging => logging.AddProvider(exporter)
            .AddFilter<SampleProcessingHealth>("MiniBus.Processing", LogLevel.Warning));
        services.AddHostedService(_ => exporter);
    }

    public ILogger CreateLogger(string categoryName) => categoryName == "MiniBus.Processing" ? this : NullLogger.Instance;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    // Sample seed GUIDs, SQL outbox identities and delayed retry IDs only.
    private static bool Safe(string? id) => id is { Length: <= 70 } &&
        Regex.IsMatch(id, @"\A(?:[0-9a-fA-F]{32}|[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}|(?:v2-)?[0-9a-f]{64}|retry-[0-9A-F]{64})\z");

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (state is not IReadOnlyDictionary<string, object?> fields ||
            !Equals(fields.GetValueOrDefault("EndpointName"), endpoint))
        {
            return;
        }

        var id = fields.GetValueOrDefault("MessageId") as string;
        lock (gate)
        {
            switch (fields.GetValueOrDefault("ProcessingOutcome"))
            {
                case "failed":
                case "dead-lettered":
                    failures++;
                    if (Safe(id)) failedId = id;
                    break;
                case "retried":
                case "delayed-retry-scheduled":
                    retries++;
                    if (Safe(id)) retryId = id;
                    break;
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval ?? TimeSpan.FromSeconds(30));
        do
        {
            await PublishAsync(TimeProvider.System, stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task PublishAsync(TimeProvider clock, CancellationToken token = default)
    {
        try
        {
            var inventoryPath = Path.Combine(directory, "inventory.json");
            var billing = endpoint == "Billing";
            var peer = billing ? await ReadInventoryAsync(inventoryPath, clock.GetUtcNow(), token) : null;
            Snapshot snapshot;
            lock (gate)
            {
                var row = new Row(endpoint, failures == 0 || failedId != null ? failures : null, failedId,
                    retries == 0 || retryId != null ? retries : null, retryId);
                snapshot = new Snapshot(peer?.ObservedUtc ?? clock.GetUtcNow(),
                    billing ? [row, peer?.Endpoints[0] ?? new Row("Inventory")] : [row]);
            }

            var path = billing ? Path.Combine(directory, "processing.json") : inventoryPath;
            var temporary = path + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web), token);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync("Sample processing health write failed. Check directory access. Retrying in 30 seconds.");
        }
    }

    private static async Task<Snapshot?> ReadInventoryAsync(string path, DateTimeOffset now, CancellationToken token)
    {
        try
        {
            var data = JsonSerializer.Deserialize<Snapshot>(await File.ReadAllTextAsync(path, token), JsonSerializerOptions.Web);
            if (data?.Endpoints is [{ EndpointName: "Inventory" } row] &&
                data.ObservedUtc != default && data.ObservedUtc <= now)
            {
                var failuresValid = Valid(row.Failures, row.FailedMessageId);
                var retriesValid = Valid(row.Retries, row.RetryMessageId);
                var sanitized = new Row("Inventory",
                    failuresValid ? row.Failures : null, failuresValid ? row.FailedMessageId : null,
                    retriesValid ? row.Retries : null, retriesValid ? row.RetryMessageId : null);
                return new Snapshot(data.ObservedUtc, [sanitized]);
            }
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Billing can still report its own measurements.
        }

        await Console.Error.WriteLineAsync("Inventory health unavailable. Check the sample file and directory access.");
        return null;

        static bool Valid(long? count, string? id) => count is null or 0 ? id is null : count > 0 && Safe(id);
    }
}
