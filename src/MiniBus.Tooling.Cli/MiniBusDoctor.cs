using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Azure.Storage.Blobs;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;

namespace MiniBus.Tooling.Cli;

internal static class MiniBusDoctor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };

    internal static async Task<int> RunAsync(MiniBusToolingCliParsedCommand command, TextWriter output,
        TextWriter error, Func<string, string?> setting, CancellationToken token)
    {
        var format = command.Options.GetValueOrDefault("format", "table")?.ToLowerInvariant();
        if (command.Arguments.Count != 1 || command.DuplicateOptions.Count != 0 || format is not ("table" or "json")
            || command.Options.Any(o => string.IsNullOrWhiteSpace(o.Value) || o.Key.ToLowerInvariant() is not ("format" or "schema")))
        {
            await error.WriteLineAsync("Usage: minibus doctor [--schema MiniBus] [--format table|json]".AsMemory(), token).ConfigureAwait(false);
            return 1;
        }

        token.ThrowIfCancellationRequested();
        var checks = new List<DeploymentCheck>();
        Deployment? deployment = null;
        var path = setting("MINIBUS_TOOLING_DEPLOYMENT_FILE");
        if (string.IsNullOrWhiteSpace(path))
            checks.Add(DeploymentCheck.Unavailable("deployment", "Set MINIBUS_TOOLING_DEPLOYMENT_FILE."));
        else
            checks.Add(await ProbeAsync("deployment", async () =>
            {
                await using var file = File.OpenRead(path);
                var input = await JsonSerializer.DeserializeAsync<Deployment>(file, Json, token).ConfigureAwait(false);
                if (input?.IsValid() != true) return false;
                deployment = input;
                return true;
            }, "Invalid deployment file.", token).ConfigureAwait(false));

        var sql = setting("MINIBUS_TOOLING_SQL_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(sql))
            checks.Add(DeploymentCheck.Unavailable("sql", "Set MINIBUS_TOOLING_SQL_CONNECTION_STRING."));
        else
        {
            try
            {
                checks.AddRange(await SqlDeploymentInspector.ReadAsync(sql, command.Options.GetValueOrDefault("schema") ?? "MiniBus",
                    deployment?.Endpoints, token).ConfigureAwait(false));
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                checks.Add(new("sql", "fail", "Check SQL configuration."));
            }
        }

        if (deployment is not null)
        {
            checks.AddRange(deployment.Evaluate());
            var broker = setting(MiniBusBrokerCli.ManagementSetting);
            if (string.IsNullOrWhiteSpace(broker))
            {
                checks.Add(DeploymentCheck.Unavailable("broker", $"Set {MiniBusBrokerCli.ManagementSetting}."));
                foreach (var (index, _) in deployment.Queues.Index())
                    checks.Add(Detection($"queues[{index}]", null));
                foreach (var (index, _) in deployment.Subscriptions.Index())
                    checks.Add(Detection($"subscriptions[{index}].topic", null));
            }
            else
            {
                var client = new Lazy<ServiceBusAdministrationClient>(() => new(broker));
                checks.AddRange(await InspectBrokerAsync(deployment, () => client.Value, token).ConfigureAwait(false));
            }

            if (deployment.ClaimCheckContainer is { } container)
            {
                var storage = setting("MINIBUS_TOOLING_STORAGE_CONNECTION_STRING");
                checks.Add(string.IsNullOrWhiteSpace(storage)
                    ? DeploymentCheck.Unavailable("claimCheck", "Set MINIBUS_TOOLING_STORAGE_CONNECTION_STRING.")
                    : await InspectContainerAsync(() => new(storage, container), token).ConfigureAwait(false));
            }

            var processing = setting("MINIBUS_TOOLING_PROCESSING_FILE");
            checks.Add(string.IsNullOrWhiteSpace(processing)
                ? DeploymentCheck.Unavailable("telemetry", "Set MINIBUS_TOOLING_PROCESSING_FILE.")
                : await ProbeAsync("telemetry", async () =>
                {
                    var sample = await MiniBusHealth.ReadProcessingAsync(processing, token).ConfigureAwait(false);
                    return sample is not null && !sample.IsStale
                        && deployment.Endpoints.All(name => sample.Endpoints.Any(e =>
                            e.EndpointName == name && e.Failures.HasValue && e.Retries.HasValue));
                }, "Expected failure and retry counts for each endpoint within five minutes.", token).ConfigureAwait(false));
        }

        return await WriteReportAsync(checks, format, output, token).ConfigureAwait(false);
    }

    internal static async Task<int> WriteReportAsync(IReadOnlyList<DeploymentCheck> checks, string format,
        TextWriter output, CancellationToken token)
    {
        var report = format == "json" ? JsonSerializer.Serialize(checks, Json)
            : string.Join(Environment.NewLine, checks.Select(c => $"{c.Status,-12} {c.Check,-25} {c.Detail}".TrimEnd()));
        await output.WriteLineAsync(report.AsMemory(), token).ConfigureAwait(false);
        return checks.Any(c => c.Status == "fail") ? 1 : checks.All(c => c.Status == "pass") ? 0 : 2;
    }

    internal static Task<DeploymentCheck> InspectContainerAsync(Func<BlobContainerClient> client, CancellationToken token) =>
        ProbeAsync("claimCheck", async () =>
        {
            await client().GetPropertiesAsync(cancellationToken: token).ConfigureAwait(false);
            return true;
        }, "Container inaccessible.", token);

    private static DeploymentCheck Detection(string entity, (bool Enabled, TimeSpan Window)? evidence)
    {
        var name = $"{entity}.duplicateDetection";
        return evidence switch
        {
            null => DeploymentCheck.Unavailable(name, "Broker metadata unavailable."),
            (false, _) => new(name, "warning", "Duplicate detection disabled. Repeated sends can enqueue multiple copies."),
            (true, var window) => new(name, "pass", $"Filters repeated sends within {window:c}. Redelivery is still possible.")
        };
    }

    internal static async Task<List<DeploymentCheck>> InspectBrokerAsync(Deployment deployment,
        Func<ServiceBusAdministrationClient> client, CancellationToken token)
    {
        var results = new List<DeploymentCheck>();
        foreach (var (index, queue) in deployment.Queues.Index())
        {
            var id = $"queues[{index}]";
            (bool, TimeSpan)? detection = null;
            results.Add(await ProbeAsync(id, async () =>
            {
                var properties = (await client().GetQueueAsync(queue, token).ConfigureAwait(false)).Value;
                detection = (properties.RequiresDuplicateDetection, properties.DuplicateDetectionHistoryTimeWindow);
                return properties.Status == EntityStatus.Active
                    && properties.RequiresSession == deployment.SessionQueues.Contains(queue, StringComparer.OrdinalIgnoreCase);
            }, "Queue inactive or session mode mismatch.", token).ConfigureAwait(false));
            results.Add(Detection(id, detection));
        }

        foreach (var (index, sub) in deployment.Subscriptions.Index())
        {
            var id = $"subscriptions[{index}]";
            (bool, TimeSpan)? detection = null;
            results.Add(await ProbeAsync($"{id}.topic", async () =>
            {
                var properties = (await client().GetTopicAsync(sub.Topic, token).ConfigureAwait(false)).Value;
                detection = (properties.RequiresDuplicateDetection, properties.DuplicateDetectionHistoryTimeWindow);
                return properties.Status == EntityStatus.Active;
            }, "Topic inactive.", token).ConfigureAwait(false));
            results.Add(Detection($"{id}.topic", detection));
            results.Add(await ProbeAsync(id, async () =>
            {
                var properties = (await client().GetSubscriptionAsync(sub.Topic, sub.Name, token).ConfigureAwait(false)).Value;
                return properties.Status == EntityStatus.Active && properties.RequiresSession == sub.RequiresSession;
            }, "Subscription inactive or session mode mismatch.", token).ConfigureAwait(false));
            results.Add(await ProbeAsync($"{id}.rules", async () =>
            {
                var remaining = new Dictionary<string, string>(sub.SqlRules);
                await foreach (var rule in client().GetRulesAsync(sub.Topic, sub.Name, token).ConfigureAwait(false))
                {
                    if (!remaining.Remove(rule.Name, out var expression) || rule.Filter is not SqlRuleFilter sql
                        || sql.SqlExpression != expression) return false;
                }
                return remaining.Count == 0;
            }, "SQL rule names or expressions differ.", token).ConfigureAwait(false));
        }
        return results;
    }

    private static async Task<DeploymentCheck> ProbeAsync(string name, Func<Task<bool>> read,
        string failure, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return DeploymentCheck.Evaluate(name, await read().ConfigureAwait(false), failure);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            var cause = error is ServiceBusException { InnerException: RequestFailedException inner } ? inner : error;
            return cause switch
            {
                UnauthorizedAccessException or RequestFailedException { Status: 401 or 403 } => DeploymentCheck.Blocked(name),
                RequestFailedException { Status: 404 } or ServiceBusException { Reason: ServiceBusFailureReason.MessagingEntityNotFound }
                    => new(name, "fail", "Resource missing."),
                RequestFailedException { Status: 405 or 501 } or NotSupportedException
                    => DeploymentCheck.Unavailable(name, "Operation unsupported."),
                _ => new(name, "fail", "Check configuration and connectivity.")
            };
        }
    }
}
