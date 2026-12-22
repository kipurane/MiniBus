using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using MiniBus.Core.Auditing;
using MiniBus.Core.Contracts;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;

#if DEBUG
throw new InvalidOperationException("Run the performance tests with -c Release.");
#else
Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}");
Console.WriteLine($"{"Case",-32} {"median ns/op",14} {"ops/s",14} {"B/op",12}");
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var serializer = new SystemTextJsonMessageSerializer(options);
foreach (var kib in new[] { 1, 64, 256 })
{
    var message = new Payload(new string('x', kib * 1024));
    BinaryData Serialize() => serializer.Serialize(message, typeof(Payload));
    BinaryData Utf8() => new(JsonSerializer.SerializeToUtf8Bytes(message, typeof(Payload), options));
    var body = Serialize();
    if (!body.ToMemory().Span.SequenceEqual(Utf8().ToMemory().Span) ||
        !message.Equals(serializer.Deserialize(body, typeof(Payload))))
    {
        throw new InvalidOperationException("Message serialization mismatch.");
    }

    var audit = new MiniBusAuditRecord("a", "endpoint", "m", "c", null, nameof(Payload),
        MiniBusAuditProcessingOutcome.Completed, DateTimeOffset.UnixEpoch, null,
        new Dictionary<string, string>(), MiniBusAuditBodyCaptureMode.InlineBody, body,
        null, null, null, new Dictionary<string, string>(), null, null, null, null, null);
    BinaryData Audit() => MiniBusAuditEnvelopeJsonSerializer.Serialize(audit);
    using (var json = JsonDocument.Parse(Audit().ToMemory()))
    {
        if (!body.ToMemory().Span.SequenceEqual(json.RootElement.GetProperty("bodyBase64").GetBytesFromBase64()))
        {
            throw new InvalidOperationException("Audit body mismatch.");
        }
    }

    if (kib == 1)
    {
        var metadata = audit with { BodyCaptureMode = MiniBusAuditBodyCaptureMode.None, Body = null };
        Measure("Audit metadata only", () => MiniBusAuditEnvelopeJsonSerializer.Serialize(metadata));
    }
    Measure($"Serialize {kib} KiB", Serialize);
    Measure($"UTF-8 reference {kib} KiB", Utf8);
    Measure($"Deserialize {kib} KiB", () => serializer.Deserialize(body, typeof(Payload)));
    Measure($"Audit inline {kib} KiB", Audit);
}

var registry = new SagaRegistry();
var key = typeof(int);
for (var count = 1; count <= 64; count++)
{
    // Generate distinct closed message types outside the timed lookup.
    typeof(SagaRegistry).GetMethod(nameof(SagaRegistry.Register))!
        .MakeGenericMethod(typeof(Workflow<>).MakeGenericType(key), typeof(State))
        .Invoke(registry, null);
    key = key.MakeArrayType();
    if (count is 1 or 16 or 64)
    {
        MeasureLookup(typeof(Start<int>), "exact", 1);
        MeasureLookup(typeof(Derived), "derived", 1);
        MeasureLookup(typeof(Payload), "miss", 0);
    }

    void MeasureLookup(Type type, string label, int expected)
    {
        object Lookup() => registry.GetDefinitionsForMessage(type);
        if (registry.GetDefinitionsForMessage(type).Count != expected)
        {
            throw new InvalidOperationException($"Unexpected saga matches for {type}.");
        }
        Measure($"Saga {label}, types={count}", Lookup);
    }
}

static void Measure(string name, Func<object> operation)
{
    // Calibrate each synchronous case independently, excluding setup and warm-up.
    var iterations = 1;
    RunBatch();
    while (RunBatch() < 0.015)
    {
        iterations *= 2;
    }

    var samples = new double[11];
    var startBytes = GC.GetAllocatedBytesForCurrentThread();
    for (var i = 0; i < samples.Length; i++)
    {
        samples[i] = RunBatch() / iterations;
    }
    var bytes = (GC.GetAllocatedBytesForCurrentThread() - startBytes) / (double)iterations / samples.Length;
    Array.Sort(samples);
    var median = samples[samples.Length / 2];
    Console.WriteLine($"{name,-32} {median * 1e9,14:F1} {1 / median,14:F0} {bytes,12:F1}");

    double RunBatch()
    {
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < iterations; i++)
        {
            GC.KeepAlive(operation());
        }
        return Stopwatch.GetElapsedTime(start).TotalSeconds;
    }
}
#endif

sealed record Payload(string Text) : IMessage;
record Start<T> : IMessage;
sealed record Derived : Start<int>;

sealed class Workflow<T> : MiniBusSaga<State>
{
    public override void ConfigureHowToFindSaga(SagaMapper<State> mapper) =>
        mapper.StartsWith<Start<T>>(static _ => "key");
}

sealed class State : ISagaData
{
    public Guid Id { get; set; }
    public string CorrelationId { get; set; } = "";
    public bool IsCompleted { get; set; }
}
