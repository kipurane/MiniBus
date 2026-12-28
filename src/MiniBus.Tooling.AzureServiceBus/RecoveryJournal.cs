using System.Text.Json;
using System.Text.Json.Serialization;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.AzureServiceBus;

[JsonConverter(typeof(JsonStringEnumConverter<RecoveryStage>))]
internal enum RecoveryStage
{
    SendUnknown,
    Sent,
    CompletionUnknown,
    Completed
}

internal sealed class RecoveryJournal : IDisposable
{
    private readonly FileStream _file;
    private readonly DeadLetterPreview _preview;
    private readonly string _actor;
    private readonly string _reason;

    public bool Sent { get; }

    public RecoveryJournal(string directory, DeadLetterPreview preview, string actor, string reason)
    {
        _preview = preview;
        _actor = actor;
        _reason = reason;
        var path = Path.Combine(directory, preview.RecoveryId + ".jsonl");
        _file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (_file.Length == 0)
            {
                return;
            }

            using var reader = new StreamReader(_file, leaveOpen: true);
            Entry? last = null;
            while (reader.ReadLine() is { } line)
            {
                last = JsonSerializer.Deserialize<Entry>(line);
            }

            // Only a durable acknowledgement permits settlement without a new send.
            if (last?.Stage is not (RecoveryStage.Sent or RecoveryStage.CompletionUnknown)
                || last.Preview.RecoveryId != preview.RecoveryId || last.Preview.Destination != preview.Destination)
            {
                throw new InvalidOperationException("Recovery blocked. Reconcile the existing journal.");
            }

            Sent = true;
        }
        catch
        {
            _file.Dispose();
            throw;
        }
    }

    private static readonly JsonSerializerOptions StatusOptions = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    public static async Task<DeadLetterRecoveryStatus> ReadStatusAsync(string directory, string recoveryId,
        string ns, string entity, string? topic, string destination, CancellationToken token)
    {
        try
        {
            var path = Path.Combine(directory, recoveryId + ".jsonl");
            using var reader = new StreamReader(path);
            DeadLetterPreview? first = null;
            var status = DeadLetterRecoveryStatus.Unavailable;
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                token.ThrowIfCancellationRequested();
                var entry = JsonSerializer.Deserialize<StatusEntry>(line, StatusOptions);
                if (entry?.Preview is not { } preview || entry.At == default ||
                    string.IsNullOrWhiteSpace(entry.Actor) || string.IsNullOrWhiteSpace(entry.Reason) ||
                    entry.Reason.Length > 256 || preview.RecoveryId != recoveryId ||
                    preview.Namespace != ns || preview.Entity != entity || preview.Topic != topic ||
                    preview.Destination != destination || preview.EnqueuedAt == default ||
                    preview.SequenceNumber <= 0 || preview.ExpiresAt == default ||
                    first != null && first != (preview with { ExpiresAt = first.ExpiresAt }))
                {
                    return DeadLetterRecoveryStatus.Unavailable;
                }

                first ??= preview;
                status = (status, entry.Stage) switch
                {
                    (DeadLetterRecoveryStatus.Unavailable, nameof(RecoveryStage.SendUnknown)) => DeadLetterRecoveryStatus.SendUnknown,
                    (DeadLetterRecoveryStatus.SendUnknown, nameof(RecoveryStage.Sent)) => DeadLetterRecoveryStatus.Sent,
                    (DeadLetterRecoveryStatus.Sent or DeadLetterRecoveryStatus.CompletionUnknown,
                        nameof(RecoveryStage.CompletionUnknown)) => DeadLetterRecoveryStatus.CompletionUnknown,
                    (DeadLetterRecoveryStatus.CompletionUnknown, nameof(RecoveryStage.Completed)) => DeadLetterRecoveryStatus.Completed,
                    _ => DeadLetterRecoveryStatus.Unavailable
                };
                if (status == DeadLetterRecoveryStatus.Unavailable)
                    return status;
            }
            return status;
        }
        catch (FileNotFoundException)
        {
            return DeadLetterRecoveryStatus.Missing;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException)
        {
            return DeadLetterRecoveryStatus.Unavailable;
        }
    }

    private sealed record StatusEntry(DateTimeOffset At, DeadLetterPreview Preview, string Actor, string Reason, string Stage);

    public void Record(RecoveryStage stage)
    {
        var entry = new Entry(DateTimeOffset.UtcNow, _preview, _actor, _reason, stage);
        _file.Write(JsonSerializer.SerializeToUtf8Bytes(entry));
        _file.WriteByte((byte)'\n');
        _file.Flush(flushToDisk: true);
    }

    public void Dispose() => _file.Dispose();

    private sealed record Entry(DateTimeOffset At, DeadLetterPreview Preview, string Actor, string Reason, RecoveryStage Stage);
}
