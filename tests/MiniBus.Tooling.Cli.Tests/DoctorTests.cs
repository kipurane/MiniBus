using System.Text.Json;
using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using MiniBus.Tooling.Core;
using Xunit;

namespace MiniBus.Tooling.Cli.Tests;

public sealed class DoctorTests
{
    private const string Manifest = """
        {
          "endpoints":["Billing"], "dispatchers":{"worker":["Billing"]},
          "maxAttempts":3, "initialRetrySeconds":10, "replaySeconds":100, "scheduleSeconds":20,
          "inboxRetentionSeconds":100, "failedOutboxRetentionSeconds":null, "payloadRetentionSeconds":150,
          "queues":["orders"], "claimCheckContainer":"payloads",
          "subscriptions":[{"topic":"events","name":"billing","sqlRules":{"paid":"paid = 1"}}]
        }
        """;

    [Fact]
    public async Task SampleExporter_PeriodicPublicationRestoresMissingSnapshotAndStopsWithHost()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "inventory.json");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var exporter = new Samples.SampleProcessingHealth(directory.FullName, "Inventory", TimeSpan.FromMilliseconds(50));
            await exporter.StartAsync(timeout.Token);
            async Task WaitForSnapshot()
            {
                while (!File.Exists(path))
                {
                    await Task.Delay(20, timeout.Token);
                }
            }

            await WaitForSnapshot();
            File.Delete(path);
            await WaitForSnapshot();
            await exporter.StopAsync(timeout.Token);
            var contents = await File.ReadAllTextAsync(path);
            await Task.Delay(150, timeout.Token);
            Assert.Equal(contents, await File.ReadAllTextAsync(path));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task SampleExporter_ReportsCoverageThroughDoctorAndHealth()
    {
        var config = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(config, Manifest.Replace("[\"Billing\"]", "[\"Billing\",\"Inventory\"]"));
            await MiniBus.Tests.SampleHealthScenario.ExerciseAsync(async (path, covered) =>
            {
                string? Setting(string key) => key switch
                {
                    "MINIBUS_TOOLING_DEPLOYMENT_FILE" => config,
                    "MINIBUS_TOOLING_PROCESSING_FILE" => path,
                    _ => null
                };
                var doctor = new StringWriter();
                var code = await MiniBusToolingCliProgram.RunAsync(["doctor", "--format", "json"],
                    doctor, TextWriter.Null, getSetting: Setting);
                var checks = JsonSerializer.Deserialize<DeploymentCheck[]>(doctor.ToString(), JsonSerializerOptions.Web)!;
                Assert.Equal(covered ? "pass" : "fail", checks.Single(c => c.Check == "telemetry").Status);
                Assert.Equal(covered ? 2 : 1, code);
                var health = new StringWriter();
                Assert.Equal(0, await MiniBusToolingCliProgram.RunAsync(["health", "--format", "json"],
                    health, TextWriter.Null, getSetting: Setting));
                return JsonSerializer.Deserialize<JsonElement>(health.ToString()).GetProperty("processing");
            });
        }
        finally
        {
            File.Delete(config);
        }
    }

    [Fact]
    public async Task Doctor_ReportsIndependentChecksAndSanitizesInvalidInputs()
    {
        var config = Path.GetTempFileName();
        var telemetry = Path.GetTempFileName();
        try
        {
            var settings = new Dictionary<string, string>
            {
                ["MINIBUS_TOOLING_DEPLOYMENT_FILE"] = config,
                ["MINIBUS_TOOLING_PROCESSING_FILE"] = telemetry
            };
            async Task<DeploymentCheck[]> Run(int expected)
            {
                var output = new StringWriter();
                var error = new StringWriter();
                var code = await MiniBusToolingCliProgram.RunAsync(["doctor", "--format", "json"],
                    output, error, getSetting: key => settings.GetValueOrDefault(key));
                Assert.Equal(expected, code);
                Assert.Empty(error.ToString());
                Assert.DoesNotContain("private", output.ToString());
                return JsonSerializer.Deserialize<DeploymentCheck[]>(output.ToString(), JsonSerializerOptions.Web)!;
            }

            Task Observe(int minutes) => File.WriteAllTextAsync(telemetry, JsonSerializer.Serialize(new
            {
                observedUtc = DateTimeOffset.UtcNow.AddMinutes(minutes),
                endpoints = new[] { new { endpointName = "Billing", failures = 1, failedMessageId = "private", retries = 0 } }
            }));
            await File.WriteAllTextAsync(config, Manifest);
            await Observe(0);
            var partial = await Run(2);
            Assert.Equal(["sql", "endpoints[0].inbox", "broker", "queues[0].duplicateDetection",
                "subscriptions[0].topic.duplicateDetection", "claimCheck"], partial.Where(c => c.Status == "unavailable").Select(c => c.Check));
            Assert.Equal(["deployment", "dispatchers", "retry", "retention.inbox", "retention.failedOutbox", "retention.payload", "telemetry"],
                partial.Where(c => c.Status == "pass").Select(c => c.Check));

            // Schedule and two retry delays need 50 seconds before any positive recovery window.
            var missingReplay = Manifest.Replace("\"replaySeconds\":100,", "");
            await File.WriteAllTextAsync(config, missingReplay.Replace("150", "51"));
            var incomplete = await Run(2);
            Assert.Equal("unavailable", incomplete.Single(c => c.Check == "retention.inbox").Status);
            Assert.Equal("unavailable", incomplete.Single(c => c.Check == "retention.payload").Status);
            await File.WriteAllTextAsync(config, missingReplay.Replace("150", "50"));
            Assert.Equal("fail", (await Run(1)).Single(c => c.Check == "retention.payload").Status);

            var sessions = Manifest.Replace("\"queues\":", "\"sessionQueues\":[\"orders\"], \"queues\":")
                .Replace("\"sqlRules\":", "\"requiresSession\":true, \"sqlRules\":");
            await File.WriteAllTextAsync(config, sessions);
            Assert.Contains(await Run(2), c => c.Check == "deployment" && c.Status == "pass");
            await File.WriteAllTextAsync(config, sessions.Replace("\"sessionQueues\":[\"orders\"]", "\"sessionQueues\":[\"unknown\"]"));
            Assert.Contains(await Run(1), c => c.Check == "deployment" && c.Status == "fail");

            await File.WriteAllTextAsync(config, Manifest);
            await Observe(-6);
            Assert.Equal("telemetry", Assert.Single(await Run(1), c => c.Status == "fail").Check);
            await File.WriteAllTextAsync(config, Manifest.Replace("150", "149"));
            Assert.Contains(await Run(1), c => c.Check == "retention.payload" && c.Status == "fail");

            await File.WriteAllTextAsync(config, Manifest.Replace("3,", "0,").Replace("100,", "0,").Replace("null", "3600")
                .Replace("\"worker\":[\"Billing\"]", ""));
            settings["MINIBUS_TOOLING_SQL_CONNECTION_STRING"] = "private";
            settings[MiniBusBrokerCli.ManagementSetting] = "private";
            settings["MINIBUS_TOOLING_STORAGE_CONNECTION_STRING"] = "private";
            var failures = await Run(1);
            Assert.All(failures.Skip(1), c => Assert.Equal(c.Check.EndsWith(".duplicateDetection")
                || c.Check == "endpoints[0].inbox" ? "unavailable" : "fail", c.Status));
            Assert.Contains(failures, c => c.Check == "dispatchers");
            await File.WriteAllTextAsync(config, "private");
            Assert.Contains(await Run(1), c => c.Check == "deployment" && c.Status == "fail");
        }
        finally
        {
            File.Delete(config);
            File.Delete(telemetry);
        }
    }

    [Fact]
    public void Deployment_FlagsOverlappingOwnersAndAccountsForCappedBackoff()
    {
        var input = JsonSerializer.Deserialize<Deployment>(Manifest, JsonSerializerOptions.Web)!;
        input.Dispatchers.Add("second", ["Billing"]);
        // Eight retries use 1 + 2 + 4 + 8 + 16 + 32 + 64 + 64 delay units.
        var deployment = input with { MaxAttempts = 9, PayloadRetentionSeconds = 2030 };
        Assert.Equal("dispatchers", Assert.Single(deployment.Evaluate(), c => c.Status == "fail").Check);
        var shortRetention = deployment with { PayloadRetentionSeconds = 2029 };
        Assert.Contains(shortRetention.Evaluate(), c => c.Check == "retention.payload" && c.Status == "fail");
    }

    [Fact]
    public async Task Doctor_HandlesMissingSettingsUsageAndCancellation()
    {
        var output = new StringWriter();
        Assert.Equal(2, await MiniBusToolingCliProgram.RunAsync(["doctor"], output, TextWriter.Null, getSetting: _ => null));
        Assert.Contains("unavailable", output.ToString());
        Assert.Contains("MINIBUS_TOOLING_DEPLOYMENT_FILE", output.ToString());
        Assert.Equal(1, await MiniBusToolingCliProgram.RunAsync(["doctor", "--fix"], output, TextWriter.Null));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MiniBusToolingCliProgram.RunAsync(
            ["doctor"], output, TextWriter.Null, new CancellationToken(true)));
    }

    [Fact]
    public async Task Doctor_DistinguishesDeniedMissingAndUnexpectedRules()
    {
        var deployment = JsonSerializer.Deserialize<Deployment>(Manifest, JsonSerializerOptions.Web)!;
        var broker = new Broker();
        var result = await MiniBusDoctor.InspectBrokerAsync(deployment, () => broker, default);
        Assert.Equal(["blocked", "unavailable", "fail", "unavailable", "unavailable", "pass"], result.Select(c => c.Status));
        Assert.DoesNotContain("private", JsonSerializer.Serialize(result));

        broker.ExtraRule = true;
        Assert.Equal("fail", (await MiniBusDoctor.InspectBrokerAsync(deployment, () => broker, default)).Last().Status);
        broker.ExtraRule = false;
        deployment.Subscriptions[0].SqlRules["paid"] = "paid = 0";
        Assert.Equal("fail", (await MiniBusDoctor.InspectBrokerAsync(deployment, () => broker, default)).Last().Status);
        Assert.Equal("pass", (await MiniBusDoctor.InspectContainerAsync(() => new Container(200), default)).Status);
        Assert.Equal("blocked", (await MiniBusDoctor.InspectContainerAsync(() => new Container(403), default)).Status);
        Assert.Equal("fail", (await MiniBusDoctor.InspectContainerAsync(() => new Container(404), default)).Status);
    }

    [Theory]
    [InlineData(true, true, "pass")]
    [InlineData(false, false, "pass")]
    [InlineData(true, false, "fail")]
    [InlineData(false, true, "fail")]
    public async Task Doctor_ChecksSessionModes(bool expected, bool actual, string status)
    {
        var deployment = JsonSerializer.Deserialize<Deployment>(Manifest, JsonSerializerOptions.Web)!;
        deployment = deployment with { SessionQueues = expected ? ["orders"] : [] };
        deployment.Subscriptions[0] = deployment.Subscriptions[0] with { RequiresSession = expected };
        Assert.True(deployment.IsValid());
        Assert.False((deployment with { SessionQueues = ["unknown"] }).IsValid());
        var checks = await MiniBusDoctor.InspectBrokerAsync(deployment, () => new SessionBroker(actual), default);
        Assert.Equal(status, checks.Single(c => c.Check == "queues[0]").Status);
        Assert.Equal(status, checks.Single(c => c.Check == "subscriptions[0]").Status);
    }

    [Theory]
    [InlineData(101, 100, "pass", 2)]
    [InlineData(100, 100, "pass", 2)]
    [InlineData(99, 100, "fail", 1)]
    [InlineData(null, 100, "unavailable", 2)]
    [InlineData(100, null, "unavailable", 2)]
    public async Task Doctor_SeparatesInboxUseFromRetention(int? retention, int? replay, string expected, int exit)
    {
        var config = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new
            {
                endpoints = new[] { "Billing", "billing", "Inventory" },
                dispatchers = new { worker = new[] { "Billing", "billing", "Inventory" } },
                inboxEnabled = new Dictionary<string, bool> { ["Billing"] = true, ["billing"] = false },
                inboxRetentionSeconds = retention, replaySeconds = replay,
                maxAttempts = 2, initialRetrySeconds = 1, scheduleSeconds = 0,
                failedOutboxRetentionSeconds = (int?)null, payloadRetentionSeconds = 0,
                queues = new[] { "orders" }, subscriptions = Array.Empty<object>(), claimCheckContainer = (string?)null
            }));
            async Task<string> Run(string format)
            {
                var output = new StringWriter();
                Assert.Equal(exit, await MiniBusToolingCliProgram.RunAsync(["doctor", "--format", format],
                    output, TextWriter.Null, getSetting: key => key == "MINIBUS_TOOLING_DEPLOYMENT_FILE" ? config : null));
                return output.ToString();
            }

            var checks = JsonSerializer.Deserialize<DeploymentCheck[]>(await Run("json"), JsonSerializerOptions.Web)!;
            Assert.Equal(["pass", "warning", "unavailable"], checks.Where(c => c.Check.EndsWith(".inbox")
                && c.Check.StartsWith("endpoints")).Select(c => c.Status));
            Assert.Equal(expected, checks.Single(c => c.Check == "retention.inbox").Status);
            var table = await Run("table");
            Assert.Contains("Inbox disabled", table);
            Assert.Contains("endpoints[2].inbox", table);
        }
        finally
        {
            File.Delete(config);
        }
    }

    [Theory]
    [InlineData(true, "pass", "warning")]
    [InlineData(false, "warning", "pass")]
    public async Task Doctor_ReportsQueueAndTopicDetectionIndependently(bool queue, string queueStatus, string topicStatus)
    {
        var deployment = JsonSerializer.Deserialize<Deployment>(Manifest, JsonSerializerOptions.Web)!;
        var broker = new SessionBroker(enabled: true, queueDetection: queue, topicDetection: !queue);
        var checks = await MiniBusDoctor.InspectBrokerAsync(deployment, () => broker, default);
        Assert.Equal("fail", checks.Single(c => c.Check == "queues[0]").Status);
        Assert.Equal(queueStatus, checks.Single(c => c.Check == "queues[0].duplicateDetection").Status);
        Assert.Equal(topicStatus, checks.Single(c => c.Check == "subscriptions[0].topic.duplicateDetection").Status);
        Assert.Contains(queue ? "00:10:00" : "00:05:00",
            checks.Single(c => c.Check.EndsWith(".duplicateDetection") && c.Status == "pass").Detail);
        Assert.Contains("disabled", checks.Single(c => c.Status == "warning").Detail);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("json")]
    public async Task Doctor_BrokerWarningAloneReturnsTwo(string format)
    {
        var deployment = JsonSerializer.Deserialize<Deployment>(Manifest, JsonSerializerOptions.Web)!;
        var broker = new SessionBroker(enabled: false, queueDetection: false, topicDetection: true);
        var checks = await MiniBusDoctor.InspectBrokerAsync(deployment, () => broker, default);
        Assert.Equal("warning", Assert.Single(checks, c => c.Status != "pass").Status);
        var output = new StringWriter();
        Assert.Equal(2, await MiniBusDoctor.WriteReportAsync(checks, format, output, default));
        Assert.Contains("queues[0].duplicateDetection", output.ToString());
        Assert.Contains("warning", output.ToString());
        Assert.Contains("subscriptions[0].topic.duplicateDetection", output.ToString());
        Assert.Contains("Redelivery is still possible", output.ToString());
    }

    private sealed class SessionBroker(bool enabled, bool queueDetection = false, bool topicDetection = false) : Broker
    {
        public override Task<Response<QueueProperties>> GetQueueAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromResult(Response.FromValue(ServiceBusModelFactory.QueueProperties(name,
                requiresDuplicateDetection: queueDetection, status: EntityStatus.Active, requiresSession: enabled,
                lockDuration: TimeSpan.FromSeconds(30), maxSizeInMegabytes: 1024,
                defaultMessageTimeToLive: TimeSpan.FromDays(1), autoDeleteOnIdle: TimeSpan.FromHours(1),
                duplicateDetectionHistoryTimeWindow: TimeSpan.FromMinutes(10), maxDeliveryCount: 10,
                userMetadata: "", forwardTo: null, forwardDeadLetteredMessagesTo: null), null!));

        public override Task<Response<TopicProperties>> GetTopicAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromResult(Response.FromValue(ServiceBusModelFactory.TopicProperties(name, 1024, topicDetection,
                TimeSpan.FromDays(1), TimeSpan.FromHours(1), TimeSpan.FromMinutes(5), true, EntityStatus.Active, false), null!));

        public override Task<Response<SubscriptionProperties>> GetSubscriptionAsync(string topicName, string subscriptionName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Response.FromValue(ServiceBusModelFactory.SubscriptionProperties(topicName, subscriptionName,
                TimeSpan.FromSeconds(30), enabled, TimeSpan.FromDays(1), TimeSpan.FromHours(1), false, 10, true,
                EntityStatus.Active, null, null, ""), null!));
    }

    private sealed class Container(int status) : BlobContainerClient
    {
        public override Task<Response<BlobContainerProperties>> GetPropertiesAsync(
            BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default) =>
            status == 200 ? Task.FromResult(Response.FromValue<BlobContainerProperties>(null!, null!))
                : throw new RequestFailedException(status, "private");
    }

    private class Broker : ServiceBusAdministrationClient
    {
        public bool ExtraRule { get; set; }
        public override Task<Response<QueueProperties>> GetQueueAsync(string name, CancellationToken cancellationToken = default) =>
            throw new ServiceBusException(false, "private", innerException: new RequestFailedException(403, "private"));

        public override Task<Response<TopicProperties>> GetTopicAsync(string name, CancellationToken cancellationToken = default) =>
            throw new RequestFailedException(404, "private");

        public override Task<Response<SubscriptionProperties>> GetSubscriptionAsync(string topicName, string subscriptionName,
            CancellationToken cancellationToken = default) => throw new RequestFailedException(501, "private");

        public override AsyncPageable<RuleProperties> GetRulesAsync(string topicName, string subscriptionName,
            CancellationToken cancellationToken = default)
        {
            var rules = new List<RuleProperties>
            {
                ServiceBusModelFactory.RuleProperties("paid", new SqlRuleFilter("paid = 1"), null)
            };
            if (ExtraRule) rules.Add(ServiceBusModelFactory.RuleProperties("$Default", new TrueRuleFilter(), null));
            return AsyncPageable<RuleProperties>.FromPages([Page<RuleProperties>.FromValues(rules, null, null!)]);
        }
    }
}
