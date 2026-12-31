using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Web;

internal static class QuarantineRisk
{
    private sealed record Observation(string Source, DateTimeOffset AtUtc);
    private sealed record Receiver(string Endpoint, JsonElement Effect);
    private sealed record Evidence(string Sender, string OutgoingMessageId, JsonElement Acceptance, Receiver[] Receivers);
    private sealed record ReceiverRisk(string Endpoint, DateTimeOffset? ProcessedUtc, Observation? Effect);

    internal static async Task<IResult> ReadAsync(Guid? operationId, IConfiguration configuration,
        [FromServices] IMiniBusOutboxToolingReader outbox, [FromServices] IMiniBusInboxToolingReader inbox,
        CancellationToken token)
    {
        if (operationId is null) return Results.BadRequest();
        MiniBusToolingQueryResult<MiniBusOutboxRecord> result;
        try
        {
            result = await outbox.ListAsync(new MiniBusToolingQueryFilter
            {
                OutboxOperationId = operationId,
                Status = nameof(MiniBusOutboxStatus.Quarantined),
                Limit = 1
            }, token);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return Results.StatusCode(503);
        }

        if (!result.IsSupported || result.IsTruncated) return Results.StatusCode(503);
        if (result.Records is not [var row] || row.Id != operationId || row.Status != MiniBusOutboxStatus.Quarantined)
            return Results.NotFound();

        var evidence = await LoadAsync(configuration["MiniBus:Tooling:QuarantineEvidenceDirectory"], row, token);
        var receivers = new List<ReceiverRisk>();
        foreach (var receiver in evidence?.Receivers ?? [])
        {
            token.ThrowIfCancellationRequested();
            var processed = await FindCommitAsync(inbox, receiver.Endpoint, row.OutgoingMessageId, token);
            receivers.Add(new(receiver.Endpoint,
                processed >= row.CreatedUtc && processed <= DateTimeOffset.UtcNow ? processed : null,
                Confirmed(receiver.Effect, row.CreatedUtc)));
        }

        return Results.Ok(new
        {
            row.OutgoingMessageId,
            Acceptance = Confirmed(evidence?.Acceptance ?? default, row.CreatedUtc),
            Receivers = receivers,
            CheckedUtc = DateTimeOffset.UtcNow
        });
    }

    private static Observation? Confirmed(JsonElement value, DateTimeOffset created)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(source.GetString()) ||
            !value.TryGetProperty("atUtc", out var time) || time.ValueKind != JsonValueKind.String ||
            !time.TryGetDateTimeOffset(out var at) || at < created || at > DateTimeOffset.UtcNow)
            return null;

        var timestamp = time.GetString()!;
        return timestamp.EndsWith('Z') || timestamp.EndsWith("+00:00", StringComparison.Ordinal)
            ? new Observation(source.GetString()!, at)
            : null;
    }

    private static async Task<Evidence?> LoadAsync(string? directory, MiniBusOutboxRecord row, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        try
        {
            await using var stream = File.OpenRead(Path.Combine(directory, $"{row.Id:D}.json"));
            if (stream.Length > 65536) return null;
            var evidence = await JsonSerializer.DeserializeAsync<Evidence>(stream, JsonSerializerOptions.Web, token);
            if (evidence is null || evidence.Sender != row.EndpointName ||
                evidence.OutgoingMessageId != row.OutgoingMessageId ||
                evidence.Receivers is not { Length: <= 32 } receivers ||
                receivers.Any(r => string.IsNullOrWhiteSpace(r?.Endpoint)) ||
                receivers.DistinctBy(r => r.Endpoint).Count() != receivers.Length) return null;
            return evidence;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<DateTimeOffset?> FindCommitAsync(IMiniBusInboxToolingReader inbox,
        string endpoint, string outgoingId, CancellationToken token)
    {
        try
        {
            var result = await inbox.ListAsync(new MiniBusToolingQueryFilter
            {
                EndpointName = endpoint, MessageId = outgoingId, Limit = 1
            }, token);
            if (result.IsSupported && !result.IsTruncated && result.Records is [var record] &&
                record.EndpointName == endpoint && record.MessageId == outgoingId)
                return record.ProcessedUtc;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // A receiver may be unavailable independently of the other evidence.
        }
        return null;
    }
}
