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
