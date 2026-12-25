using System.Globalization;
using System.Text.Json;
using MiniBus.Tooling.AzureServiceBus;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Cli;

internal static class MiniBusBrokerCli
{
    internal const string ManagementSetting = "MINIBUS_TOOLING_SERVICEBUS_MANAGEMENT_CONNECTION_STRING";
    internal const string PeekSetting = "MINIBUS_TOOLING_SERVICEBUS_CONNECTION_STRING";
    private const int DefaultPeekLimit = 20;

    internal static async Task<int> RunAsync(
        MiniBusToolingCliParsedCommand command, TextWriter output, TextWriter error, CancellationToken cancellationToken,
        Func<string, string?>? getSetting = null,
        Func<string, IMiniBusBrokerInventoryReader>? createInventory = null,
        Func<string, IMiniBusDeadLetterReader>? createPeekReader = null)
    {
        if (!TryParse(command, out var request, out var usageError))
        {
            await error.WriteLineAsync(usageError.AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        var setting = request.IsDeadLetterRead ? PeekSetting : ManagementSetting;
        var connectionString = (getSetting ?? Environment.GetEnvironmentVariable)(setting);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            var diagnostic = $"Set {setting} to use this Service Bus command.";
            await error.WriteLineAsync(diagnostic.AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        try
        {
            if (request.IsDeadLetterRead)
            {
                var reader = createPeekReader?.Invoke(connectionString) ?? new AzureServiceBusDeadLetterReader(connectionString);
                await using var lifetime = reader as IAsyncDisposable;
                var messages = await reader.PeekAsync(request.Entity!, request.Topic, request.Limit, cancellationToken)
                    .ConfigureAwait(false);
                var sample = messages.Take(request.Limit).ToArray();
                if (request.Operation == "group")
                {
                    await WriteGroupsAsync(request, sample, output, cancellationToken).ConfigureAwait(false);
                    return 0;
                }

                await WriteResultsAsync(sample, request.Json, output,
                    ["MessageId", "CorrelationId", "EnqueuedUtc", "SequenceNumber", "MessageIdentity"],
                    message => [message.MessageId, message.CorrelationId ?? "", message.EnqueuedUtc.ToString("O"),
                        message.SequenceNumber.ToString(CultureInfo.InvariantCulture), message.MessageIdentity ?? ""],
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var reader = createInventory?.Invoke(connectionString) ?? new AzureServiceBusInventoryReader(connectionString);
                var entities = await (request.Operation switch
                {
                    "queues" => reader.ListQueuesAsync(cancellationToken),
                    "topics" => reader.ListTopicsAsync(cancellationToken),
                    _ => reader.ListSubscriptionsAsync(request.Topic!, cancellationToken)
                }).ConfigureAwait(false);

                if (entities is BrokerInventoryPage { IsTruncated: true })
                {
                    await error.WriteLineAsync("Broker inventory truncated.".AsMemory(), cancellationToken).ConfigureAwait(false);
                }

                switch (request.Operation)
                {
                    case "topics":
                        await WriteResultsAsync(entities, request.Json, output, ["Topic"], entity => [entity.Name],
                            cancellationToken).ConfigureAwait(false);
                        break;
                    case "subscriptions":
                        await WriteResultsAsync(entities, request.Json, output, ["Topic", "Subscription", "Active", "DeadLetter"],
                            entity => [entity.Topic ?? "", entity.Name, FormatCount(entity.ActiveMessageCount),
                                FormatCount(entity.DeadLetterMessageCount)],
                            cancellationToken).ConfigureAwait(false);
                        break;
                    default:
                        await WriteResultsAsync(entities, request.Json, output, ["Queue", "Active", "DeadLetter"],
                            entity => [entity.Name, FormatCount(entity.ActiveMessageCount), FormatCount(entity.DeadLetterMessageCount)],
                            cancellationToken).ConfigureAwait(false);
                        break;
                }
            }

            return 0;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            var diagnostic = ServiceBusInspectionDiagnostics.Describe(exception);
            await error.WriteLineAsync(diagnostic.AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task WriteGroupsAsync(BrokerRequest request, MiniBusDeadLetterMessage[] sample,
        TextWriter output, CancellationToken cancellationToken)
    {
        const string guidance = "https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Tooling.Cli/README.md#troubleshoot-dead-letters";
        var observedUtc = DateTimeOffset.UtcNow;
        var endpoint = request.Topic is null ? request.Entity! : $"{request.Topic}/subscriptions/{request.Entity}";
        var groups = MiniBusDeadLetterGroup.FromEndpointSample(sample).Select(group => new
        {
            Reason = group.Reason.ToString(), group.MessageType, group.Count,
            group.FirstEnqueuedUtc, group.LastEnqueuedUtc, group.MissingEnqueueCount,
            group.EnqueuedByHourUtc, group.MinDeliveryCount, group.MaxDeliveryCount, group.KnownDeliveryCounts,
            Samples = group.Samples.Select(m => new
            {
                m.SequenceNumber, m.DeliveryCount, m.TraceId,
                TraceLink = request.TraceBase != null && m.TraceId != null
                    ? $"{request.TraceBase.AbsoluteUri.TrimEnd('/')}/{m.TraceId}" : null
            })
        });
        if (request.Json)
        {
            var report = new
            {
                endpoint, observedUtc, isSample = true, sampleCount = sample.Length, request.Limit,
                totalCount = (long?)null, guidance, groups
            };
            var json = JsonSerializer.Serialize(report, MiniBusToolingCliApplication.JsonOptions);
            await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
            return;
        }

        Task Line(string line) => output.WriteLineAsync(line.AsMemory(), cancellationToken);
        await Line($"Endpoint {MiniBusToolingCliApplication.SanitizeTableCell(endpoint)}");
        await Line($"Observed {observedUtc:O} | Sample {sample.Length} (limit {request.Limit}) | Total unknown");
        await Line(guidance);
        foreach (var group in groups)
        {
            foreach (var line in MiniBusToolingCliApplication.FormatTable(
                ["Reason", "Message type", "Count", "First enqueued UTC", "Last enqueued UTC"],
                [[group.Reason, group.MessageType ?? "Unknown", group.Count.ToString(CultureInfo.InvariantCulture),
                    group.FirstEnqueuedUtc?.ToString("O") ?? "Unknown", group.LastEnqueuedUtc?.ToString("O") ?? "Unknown"]]))
            {
                await Line(line);
            }

            var range = group.KnownDeliveryCounts == 0 ? "Unknown" : $"{group.MinDeliveryCount}-{group.MaxDeliveryCount}";
            await Line($"Deliveries {range} ({group.KnownDeliveryCounts} known)");
            foreach (var (hour, count) in group.EnqueuedByHourUtc)
            {
                await Line($"  Enqueued {hour:yyyy-MM-dd HH}:00 UTC | {count}");
            }
            if (group.MissingEnqueueCount > 0)
            {
                await Line($"  Missing enqueue times | {group.MissingEnqueueCount}");
            }
            foreach (var item in group.Samples)
            {
                await Line($"  Sequence {item.SequenceNumber} | Deliveries {item.DeliveryCount?.ToString() ?? "Unknown"} | Trace {item.TraceLink ?? item.TraceId ?? "Unknown"}");
            }
        }
    }

    private static bool TryParse(
        MiniBusToolingCliParsedCommand command, out BrokerRequest request, out string error)
    {
        request = default;
        if (command.DuplicateOptions.Count > 0)
        {
            error = "Broker options must not be repeated.";
            return false;
        }
        var options = command.Options;
        var format = options.GetValueOrDefault("format");
        var json = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase);
        if (options.ContainsKey("format") && !json && !string.Equals(format, "table", StringComparison.OrdinalIgnoreCase))
        {
            error = "Expected --format table or --format json.";
            return false;
        }

        var args = command.Arguments.Select(argument => argument.ToLowerInvariant()).ToArray();
        var topic = options.GetValueOrDefault("topic");
        switch (args)
        {
            case ["broker", "queues" or "topics"] when HasOnlyOptions(options, "format"):
                request = new BrokerRequest(args[1], json);
                break;
            case ["broker", "subscriptions"] when !string.IsNullOrWhiteSpace(topic)
                && HasOnlyOptions(options, "format", "topic"):
                request = new BrokerRequest("subscriptions", json, Topic: topic);
                break;
            case ["broker", "dlq", "group"] when HasOnlyOptions(options, "format", "queue", "topic", "subscription", "limit", "trace-base"):
            case ["broker", "dlq", "peek"] when HasOnlyOptions(options, "format", "queue", "topic", "subscription", "limit"):
                var queue = options.GetValueOrDefault("queue");
                var subscription = options.GetValueOrDefault("subscription");
                if (options.ContainsKey("queue")
                    ? string.IsNullOrWhiteSpace(queue) || options.ContainsKey("topic") || options.ContainsKey("subscription")
                    : string.IsNullOrWhiteSpace(topic) || string.IsNullOrWhiteSpace(subscription))
                {
                    error = "Specify --queue or both --topic and --subscription.";
                    return false;
                }

                var limit = DefaultPeekLimit;
                if (options.TryGetValue("limit", out var rawLimit)
                    && (!int.TryParse(rawLimit, NumberStyles.None, CultureInfo.InvariantCulture, out limit)
                        || limit < 1 || limit > AzureServiceBusDeadLetterReader.MaximumPeekLimit))
                {
                    error = $"Expected --limit between 1 and {AzureServiceBusDeadLetterReader.MaximumPeekLimit}.";
                    return false;
                }

                Uri? traceBase = null;
                if (options.TryGetValue("trace-base", out var value)
                    && (!Uri.TryCreate(value, UriKind.Absolute, out traceBase) || traceBase.Scheme != Uri.UriSchemeHttps
                        || traceBase.UserInfo.Length != 0 || traceBase.Query.Length != 0 || traceBase.Fragment.Length != 0))
                {
                    error = "Expected an HTTPS --trace-base without credentials, query or fragment.";
                    return false;
                }

                request = new BrokerRequest(args[2], json, queue ?? subscription, topic, limit, traceBase);
                break;
            default:
                error = "Invalid broker command or options. Use --help for usage.";
                return false;
        }

        error = "";
        return true;
    }

    private static bool HasOnlyOptions(IReadOnlyDictionary<string, string?> options, params string[] allowed) =>
        options.Keys.All(key => allowed.Contains(key, StringComparer.OrdinalIgnoreCase));

    private static string FormatCount(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "Unavailable";

    private static async Task WriteResultsAsync<T>(
        IReadOnlyList<T> records, bool json, TextWriter output, string[] headers, Func<T, string[]> toRow,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            var data = JsonSerializer.Serialize(records, MiniBusToolingCliApplication.JsonOptions);
            await output.WriteLineAsync(data.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else if (records.Count == 0)
        {
            await output.WriteLineAsync("No results.".AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            foreach (var line in MiniBusToolingCliApplication.FormatTable(headers, records.Select(toRow)))
            {
                await output.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private readonly record struct BrokerRequest(
        string Operation, bool Json, string? Entity = null, string? Topic = null, int Limit = 0, Uri? TraceBase = null)
    {
        public bool IsDeadLetterRead => Operation is "peek" or "group";
    }
}
