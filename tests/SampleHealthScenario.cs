using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MiniBus.Samples;
using MiniBus.Tooling.Core;
using Xunit;

namespace MiniBus.Tests;

internal static class SampleHealthScenario
{
    private sealed class Clock(int minutes) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(minutes);
    }

    public static async Task ExerciseAsync(Func<string, bool, Task<JsonElement>> read)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "processing.json");
            var services = new ServiceCollection();
            SampleProcessingHealth.Register(services, null, "Billing");
            Assert.Empty(services);
            SampleProcessingHealth.Register(services, directory.FullName, "Billing");
            await using var provider = services.BuildServiceProvider();
            var billing = Assert.IsType<SampleProcessingHealth>(provider.GetRequiredService<IHostedService>());
            var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("MiniBus.Processing");
            using var inventory = new SampleProcessingHealth(directory.FullName, "Inventory");
            var now = TimeProvider.System;
            var id = Guid.NewGuid().ToString("N");
            var outgoing = new string('a', 64);

            async Task Check(bool stale, ProcessingEndpoint billingRow, ProcessingEndpoint inventoryRow)
            {
                await billing.PublishAsync(now);
                var json = await read(path, !stale && billingRow.Failures.HasValue && billingRow.Retries.HasValue
                    && inventoryRow.Failures.HasValue && inventoryRow.Retries.HasValue);
                Assert.Equal(stale, json.GetProperty("isStale").GetBoolean());
                var rows = json.GetProperty("endpoints").Deserialize<ProcessingEndpoint[]>(JsonSerializerOptions.Web);
                Assert.Equal(new[] { billingRow, inventoryRow }, rows);
                Assert.DoesNotContain("private", await File.ReadAllTextAsync(path));
            }

            var zero = new ProcessingEndpoint("Billing", 0, null, 0, null);
            var unknown = new ProcessingEndpoint("Inventory", null, null, null, null);
            await Check(false, zero, unknown);
            await inventory.PublishAsync(now);
            var idle = unknown with { Failures = 0, Retries = 0 };
            await Check(false, zero, idle);

            Observe(logger, "Billing", "failed", "private");
            Observe(logger, "Inventory", "failed", id);
            Observe(logger, "Billing", "completed", id);
            Observe(logger, "Billing", "retried", id);
            await Check(false, new("Billing", null, null, 1, id), idle);
            Observe(logger, "Billing", "dead-lettered", id);
            Observe(logger, "Billing", "delayed-retry-scheduled", id);
            Observe(inventory, "Inventory", "failed", outgoing);
            await inventory.PublishAsync(now);
            var active = new ProcessingEndpoint("Billing", 2, id, 2, id);
            var failed = new ProcessingEndpoint("Inventory", 1, outgoing, 0, null);
            await Check(false, active, failed);

            var previous = await File.ReadAllTextAsync(path);
            Observe(logger, "Billing", "retried", id);
            Directory.CreateDirectory(path + ".tmp");
            await billing.PublishAsync(now);
            Assert.Equal(previous, await File.ReadAllTextAsync(path));
            Directory.Delete(path + ".tmp");

            active = active with { Retries = 3 };
            await Check(false, active, failed);
            await inventory.PublishAsync(new Clock(-6));
            await Check(true, active, failed);
            await inventory.PublishAsync(now);
            await Check(false, active, failed);
            var peer = Path.Combine(directory.FullName, "inventory.json");
            await File.WriteAllTextAsync(peer, JsonSerializer.Serialize(new
            {
                observedUtc = DateTimeOffset.UtcNow,
                endpoints = new[] { new { endpointName = "Inventory", failures = 1, failedMessageId = "private", retries = 0 } }
            }));
            await Check(false, active, unknown with { Retries = 0 });
            await File.WriteAllTextAsync(peer, "{");
            await Check(false, active, unknown);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static void Observe(ILogger logger, string endpoint, string outcome, string id) =>
        logger.Log(LogLevel.Warning, default, new Dictionary<string, object?>
        {
            ["EndpointName"] = endpoint, ["ProcessingOutcome"] = outcome, ["MessageId"] = id
        }, null, (_, _) => "private");
}
