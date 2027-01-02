using System.Text;
using System.Text.Json;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Cli;

internal static class MiniBusDiagnosticsCli
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<int> RunAsync(MiniBusToolingCliParsedCommand command, TextWriter output,
        TextWriter error, CancellationToken token)
    {
        var options = command.Options;
        var traceBase = options.GetValueOrDefault("trace-base");
        var by = options.GetValueOrDefault("by");
        if (command.Arguments.Count != 1 || command.DuplicateOptions.Count != 0
            || options.Any(pair => pair.Key.ToLowerInvariant() switch
            {
                "include-identifiers" => pair.Value is not null,
                "format" => pair.Value != "json",
                "logs" or "outbox" or "trace-base" or "id" or "by" => string.IsNullOrWhiteSpace(pair.Value),
                _ => true
            })
            || !options.ContainsKey("logs") || !options.ContainsKey("id")
            || !Enum.TryParse<DiagnosticIdentity>(by, true, out var identity)
            || !Enum.IsDefined(identity) || !identity.ToString().Equals(by, StringComparison.OrdinalIgnoreCase)
            || (traceBase != null && (!Uri.TryCreate(traceBase, UriKind.Absolute, out var uri)
                || uri.Scheme != "https" || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")))
        {
            error.WriteLine("Expected diagnostics --logs FILE --by message|correlation|causation|trace|saga --id ID. See --help.");
            return 1;
        }

        var events = new List<MiniBusDiagnosticEvent>();
        var gaps = new List<string>();
        try
        {
            using var lines = new StringReader(await ReadAsync(options["logs"]!, token).ConfigureAwait(false));
            var skipped = 0;
            while (lines.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var log = JsonSerializer.Deserialize<LogEntry>(line, Json);
                    if (log?.Category == "MiniBus.Processing") events.Add(Parse(log));
                    else if (log?.Category is null) skipped++;
                }
                catch (JsonException)
                {
                    skipped++;
                }
            }
            if (skipped > 0) gaps.Add($"Invalid log records skipped: {skipped}.");

            if (options.GetValueOrDefault("outbox") is { } file)
            {
                var snapshot = await ReadAsync(file, token).ConfigureAwait(false);
                var rows = JsonSerializer.Deserialize<MiniBusOutboxRecord[]>(snapshot, Json) ?? throw new JsonException();
                foreach (var row in rows)
                {
                    if (row is null || row.CreatedUtc == default || string.IsNullOrWhiteSpace(row.OutgoingMessageId)
                        || string.IsNullOrWhiteSpace(row.EndpointName) || row.AttemptCount < 0
                        || !Enum.IsDefined(row.Status)
                        || (row.Status == MiniBusOutboxStatus.Dispatched) != row.DispatchedUtc.HasValue)
                        throw new JsonException();

                    // SqlMiniBusOutboxWriter uses the outgoing ID for both columns on producer roots.
                    var parent = Optional(row.IncomingMessageId);
                    if (parent == row.OutgoingMessageId && parent.StartsWith("producer:", StringComparison.Ordinal)
                        && Guid.TryParseExact(parent.AsSpan("producer:".Length), "N", out var producerId)
                        && parent == $"producer:{producerId:N}")
                        parent = null;

                    var created = new MiniBusDiagnosticEvent(row.CreatedUtc, row.EndpointName, row.OutgoingMessageId,
                        "sql-created", Optional(row.CorrelationId), parent,
                        SqlClaimCount: row.AttemptCount, SqlStatus: row.Status);
                    events.Add(created);
                    if (row.DispatchedUtc is { } time)
                        events.Add(created with { Timestamp = time, ProcessingOutcome = "sql-dispatched" });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException or InvalidDataException)
        {
            error.WriteLine("Cannot read diagnostic input. Check file access, UTF-8, the 4 MiB limit and outbox JSON.");
            return 1;
        }

        var timeline = MiniBusDiagnosticTimeline.Find(events, identity, options["id"]!);
        var aliases = new Dictionary<string, string>();
        string? Display(string? id)
        {
            if (id is null || options.ContainsKey("include-identifiers")) return id;
            if (!aliases.TryGetValue(id, out var alias))
                aliases[id] = alias = $"id-{aliases.Count + 1}";
            return alias;
        }

        var result = new
        {
            identifiersIncluded = options.ContainsKey("include-identifiers"),
            gaps = gaps.Concat(timeline.Gaps),
            events = timeline.Events.Select(e => new
            {
                e.Timestamp, e.EndpointName, e.ProcessingOutcome,
                messageId = Display(e.MessageId), correlationId = Display(e.CorrelationId),
                causationId = Display(e.CausationId), sagaCorrelationId = Display(e.SagaCorrelationId),
                e.RetryAttempt, e.DelayedRetryAttempt, e.SqlClaimCount, sqlStatus = e.SqlStatus?.ToString(), e.TraceId,
                traceLink = traceBase != null && e.TraceId != null ? $"{traceBase.TrimEnd('/')}/{e.TraceId}" : null
            })
        };
        MiniBusToolingCliApplication.WriteObject(result, output, json: true);
        return 0;
    }

    private static async Task<string> ReadAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException();
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
    }

    private static string? Optional(string? id) => string.IsNullOrWhiteSpace(id) ? null : id;

    private static MiniBusDiagnosticEvent Parse(LogEntry entry)
    {
        var state = entry.State;
        if (state is null || entry.Timestamp == default || string.IsNullOrWhiteSpace(state.MessageId)
            || string.IsNullOrWhiteSpace(state.EndpointName)
            || state.ProcessingOutcome is not ("started" or "completed" or "retried" or "delayed-retry-scheduled"
                or "skipped-duplicate" or "failed" or "dead-lettered" or "saga-invoked" or "saga-completed"
                or "handler-invoked" or "outbox-committed"))
            throw new JsonException();

        var trace = entry.TraceId ?? state.TraceId;
        if (trace is null && entry.Scopes.ValueKind == JsonValueKind.Array)
        {
            foreach (var scope in entry.Scopes.EnumerateArray())
            {
                if (scope.ValueKind == JsonValueKind.Object && scope.TryGetProperty("TraceId", out var id)
                    && id.ValueKind == JsonValueKind.String)
                {
                    trace = id.GetString();
                    break;
                }
            }
        }
        if (trace is not { Length: 32 } || !trace.All(Uri.IsHexDigit) || trace.All(c => c == '0')) trace = null;
        return new(entry.Timestamp, state.EndpointName, state.MessageId, state.ProcessingOutcome,
            Optional(state.CorrelationId), Optional(state.CausationId), trace, Optional(state.SagaCorrelationId),
            state.RetryAttempt, state.DelayedRetryAttempt);
    }

    private sealed record LogEntry(DateTimeOffset Timestamp, string Category, string? TraceId, LogState? State, JsonElement Scopes);

    private sealed record LogState(string EndpointName, string MessageId, string ProcessingOutcome,
        string? CorrelationId, string? CausationId, string? TraceId, string? SagaCorrelationId,
        int? RetryAttempt, int? DelayedRetryAttempt);
}
