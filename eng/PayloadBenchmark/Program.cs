using System.Diagnostics;
using Azure.Storage.Blobs;
using MiniBus.Core.ClaimCheck;
using MiniBus.Core.Serialization;
using MiniBus.PayloadBenchmark;
using MiniBus.Persistence.AzureStorage;

if (args is not ["buffered" or "streaming"])
{
    Console.Error.WriteLine("Choose buffered or streaming. Requires local Azurite on port 10000.");
    return 1;
}

const int concurrency = 4;
const int waves = 10;
const int count = 65536;
var mode = args[0];
var container = new BlobContainerClient("UseDevelopmentStorage=true", $"payload-bench-{Guid.NewGuid():N}",
    new BlobClientOptions(BlobClientOptions.ServiceVersion.V2024_11_04));
var store = new BlobMiniBusPayloadStore(new MiniBusAzureStoragePersistenceOptions
{
    ContainerName = container.Name,
    BlobContainerClientFactory = () => container
});
IMiniBusClaimCheckPayloadStore claims = store;
var serializer = new SystemTextJsonMessageSerializer();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token = timeout.Token;
await container.CreateAsync(cancellationToken: token);
try
{
    var expected = Enumerable.Range(0, count).Select(i => i.ToString("D125")).ToArray();
    var claim = await claims.WriteAsync(serializer.Serialize(expected, typeof(string[])), cancellationToken: token);
    var reference = new MiniBusPayloadReference(claim.ContainerName, claim.BlobName, claim.PayloadId,
        claim.Length, claim.ContentType, claim.CreatedUtc, claim.ExpiresUtc);

    async Task<double> ReadOnceAsync()
    {
        var start = Stopwatch.GetTimestamp();
        var values = mode == "buffered"
            ? (string[])serializer.Deserialize(await claims.ReadAsync(claim, token), typeof(string[]))
            : await StreamingReader.ReadAsync(await store.OpenReadAsync(reference, token), token);
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (!values.SequenceEqual(expected))
        {
            throw new InvalidDataException("Decoded payload differs from the original.");
        }
        return elapsed;
    }

    await ReadOnceAsync();
    GC.Collect();
    using var process = Process.GetCurrentProcess();
    var baseline = process.WorkingSet64;
    var peak = baseline;
    using var stop = new ManualResetEventSlim();
    var sampler = new Thread(() =>
    {
        do
        {
            process.Refresh();
            peak = Math.Max(peak, process.WorkingSet64);
        } while (!stop.Wait(5));
    });
    var times = new List<double>();
    sampler.Start();
    try
    {
        for (var wave = 0; wave < waves; wave++)
        {
            times.AddRange(await Task.WhenAll(Enumerable.Range(0, concurrency).Select(_ => ReadOnceAsync())));
        }
    }
    finally
    {
        stop.Set();
        sampler.Join();
    }

    times.Sort();
    double Percentile(double p) => times[(int)Math.Ceiling(p * times.Count) - 1];
    const double mib = 1024 * 1024;
    Console.WriteLine($"{mode} bytes={claim.Length} concurrency={concurrency} reads={times.Count} " +
        $"baselineMiB={baseline / mib:F1} peakMiB={peak / mib:F1} " +
        $"p50ms={Percentile(0.50):F1} p95ms={Percentile(0.95):F1}");
}
finally
{
    await container.DeleteAsync();
    if (await container.ExistsAsync())
    {
        throw new InvalidOperationException("Benchmark container still exists.");
    }
}
return 0;
