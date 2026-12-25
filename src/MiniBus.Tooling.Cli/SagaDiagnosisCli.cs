using System.Text.Json;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Cli;

internal static class SagaDiagnosisCli
{
    private const int Limit = 100;
    private static readonly JsonSerializerOptions InputOptions = new(JsonSerializerDefaults.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed record Input(MiniBusSagaExpectation[] Expectations, Observation[]? Observations = null);
    private sealed record Observation(string CorrelationId, string DataType, string Kind,
        DateTimeOffset Timestamp, string? MessageId = null, string? Stage = null);

    public static async Task<int> RunAsync(MiniBusToolingCliParsedCommand command,
        IMiniBusSagaToolingReader sagas, IMiniBusTimelineToolingReader timeline,
        TextWriter output, TextWriter error, CancellationToken token)
    {
        var options = command.Options;
        if (command.Arguments.Count != 2 || command.DuplicateOptions.Count != 0
            || !options.ContainsKey("input") || !options.ContainsKey("correlation-id")
            || options.Any(pair => pair.Key.ToLowerInvariant() switch
            {
                "include-identifiers" => pair.Value is not null,
                "format" => pair.Value != "json",
                "input" or "correlation-id" or "schema" => string.IsNullOrWhiteSpace(pair.Value),
                _ => true
            }))
        {
            await error.WriteLineAsync("Expected sagas diagnose --correlation-id ID --input FILE [--include-identifiers].");
            return 1;
        }

        var correlation = options["correlation-id"]!;
        Input input;
        try
        {
            input = await ReadAsync(options["input"]!, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException)
        {
            await error.WriteLineAsync("Cannot read saga input. Check file access, JSON, type limits and observations (1 MiB maximum).");
            return 1;
        }

        MiniBusToolingQueryResult<MiniBusSagaRecord> rows;
        MiniBusMessageTimeline history;
        try
        {
            rows = await sagas.ListAsync(new() { CorrelationId = correlation, Limit = Limit }, token).ConfigureAwait(false);
            if (!rows.IsSupported) throw new InvalidOperationException();
            history = await timeline.ReadAsync(new() { CorrelationId = correlation, Limit = Limit }, token).ConfigureAwait(false);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            await error.WriteLineAsync("Saga or timeline data unavailable. Check SQL access and schema.");
            return 1;
        }

        var report = CreateReport(correlation, options.ContainsKey("include-identifiers"), input, rows, history);
        await output.WriteLineAsync(JsonSerializer.Serialize(report, MiniBusToolingCliApplication.JsonOptions)
            .AsMemory(), token).ConfigureAwait(false);
        return 0;
    }

    private static object CreateReport(string correlation, bool includeIdentifiers, Input input,
        MiniBusToolingQueryResult<MiniBusSagaRecord> rows, MiniBusMessageTimeline history)
    {
        var now = DateTimeOffset.UtcNow;
        var limits = input.Expectations.ToDictionary(e => e.DataType);
        var assessments = rows.Records.Where(s => s.CorrelationId == correlation)
            .Select(s => MiniBusSagaDiagnosis.Assess(s, limits.GetValueOrDefault(s.DataType), now)).ToArray();
        var observations = (input.Observations ?? []).Where(o => o.CorrelationId == correlation)
            .OrderBy(o => o.Timestamp).ToArray();
        var messages = history.Fragments.Where(f => f.Source is MiniBusTimelineSource.Inbox or MiniBusTimelineSource.Outbox
            && f.Details.GetValueOrDefault("correlationId") == correlation).ToArray();

        var gaps = new List<string>();
        if (rows.IsTruncated) gaps.Add("Saga results truncated.");
        if (history.IsTruncated) gaps.Add("Timeline truncated.");
        if (assessments.Length == 0) gaps.Add("No matching saga rows.");
        if (observations.Length == 0) gaps.Add("No matching application observations.");
        else
        {
            var observedTypes = observations.Select(o => o.DataType).ToHashSet();
            foreach (var type in observedTypes.Except(assessments.Select(s => s.DataType)))
                gaps.Add($"No matching saga row for {type}.");
            foreach (var saga in assessments.Where(s => !observedTypes.Contains(s.DataType)))
                gaps.Add($"No application observations for {saga.DataType}.");
        }
        if (messages.Length == 0) gaps.Add("No matching SQL messages.");
        foreach (var source in new[] { MiniBusTimelineSource.Inbox, MiniBusTimelineSource.Outbox })
            if (!history.Sources.Any(s => s.Source == source && s.IsAvailable))
                gaps.Add($"{source} unavailable.");

        var aliases = new Dictionary<string, string>();
        string? Display(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            if (includeIdentifiers) return id;
            if (!aliases.TryGetValue(id, out var alias)) aliases[id] = alias = $"message-{aliases.Count + 1}";
            return alias;
        }

        return new
        {
            observedUtc = now, gaps, sagas = assessments,
            messages = messages.Select(f => new
            {
                source = f.Source.ToString(), f.Timestamp, f.Kind,
                endpoint = f.Details.GetValueOrDefault("endpoint"),
                messageId = Display(f.Details.GetValueOrDefault(
                    f.Source == MiniBusTimelineSource.Inbox ? "messageId" : "outgoingMessageId"))
            }),
            observations = observations.Select(o => new
            {
                o.DataType, o.Kind, o.Timestamp, o.Stage, messageId = Display(o.MessageId)
            })
        };
    }

    private static async Task<Input> ReadAsync(string path, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        if (file.Length > 1024 * 1024) throw new JsonException();
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        var input = JsonSerializer.Deserialize<Input>(bytes, InputOptions) ?? throw new JsonException();
        var types = new HashSet<string>();
        foreach (var limit in input.Expectations)
            if (limit is null || string.IsNullOrWhiteSpace(limit.DataType) || !types.Add(limit.DataType)
                || limit.MaxAgeMinutes <= 0 || limit.MaxIdleMinutes <= 0)
                throw new JsonException();

        foreach (var item in input.Observations ?? [])
        {
            if (item is null || string.IsNullOrWhiteSpace(item.CorrelationId) || string.IsNullOrWhiteSpace(item.DataType)
                || item.Timestamp == default || item.Kind is not ("timeout-due" or "concurrency-conflict" or "missing-saga" or "summary")
                || (item.Kind == "summary") != (item.Stage is not null)
                || item.Stage is { } stage && (stage.Length is 0 or > 64
                    || stage.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')))
                throw new JsonException();
        }

        return input;
    }
}
