using System.Globalization;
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
            error.WriteLine(usageError);
            return 1;
        }

        var setting = request.Operation == "peek" ? PeekSetting : ManagementSetting;
        var connectionString = (getSetting ?? Environment.GetEnvironmentVariable)(setting);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            error.WriteLine($"Set {setting} to use this Service Bus command.");
            return 1;
        }

        try
        {
            if (request.Operation == "peek")
            {
                var reader = createPeekReader?.Invoke(connectionString) ?? new AzureServiceBusDeadLetterReader(connectionString);
                await using var lifetime = reader as IAsyncDisposable;
                var messages = await reader.PeekAsync(request.Entity!, request.Topic, request.Limit, cancellationToken)
                    .ConfigureAwait(false);
                WriteResults(messages, request.Json, output,
                    ["MessageId", "CorrelationId", "EnqueuedUtc", "SequenceNumber", "MessageIdentity"],
                    message => [message.MessageId, message.CorrelationId ?? "", message.EnqueuedUtc.ToString("O"),
                        message.SequenceNumber.ToString(CultureInfo.InvariantCulture), message.MessageIdentity ?? ""]);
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

                switch (request.Operation)
                {
                    case "topics":
                        WriteResults(entities, request.Json, output, ["Topic"], entity => [entity.Name]);
                        break;
                    case "subscriptions":
                        WriteResults(entities, request.Json, output, ["Topic", "Subscription", "Active", "DeadLetter"],
                            entity => [entity.Topic ?? "", entity.Name, FormatCount(entity.ActiveMessageCount),
                                FormatCount(entity.DeadLetterMessageCount)]);
                        break;
                    default:
                        WriteResults(entities, request.Json, output, ["Queue", "Active", "DeadLetter"],
                            entity => [entity.Name, FormatCount(entity.ActiveMessageCount), FormatCount(entity.DeadLetterMessageCount)]);
                        break;
                }
            }

            return 0;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            error.WriteLine(ServiceBusInspectionDiagnostics.Describe(exception));
            return 1;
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

                request = new BrokerRequest("peek", json, queue ?? subscription, topic, limit);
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

    private static void WriteResults<T>(
        IReadOnlyList<T> records, bool json, TextWriter output, string[] headers, Func<T, string[]> toRow)
    {
        if (json)
        {
            MiniBusToolingCliApplication.WriteObject(records, output, json: true);
        }
        else if (records.Count == 0)
        {
            output.WriteLine("No results.");
        }
        else
        {
            MiniBusToolingCliApplication.WriteTable(output, headers, records.Select(toRow));
        }
    }

    private readonly record struct BrokerRequest(
        string Operation, bool Json, string? Entity = null, string? Topic = null, int Limit = 0);
}
