using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Azure.Messaging.ServiceBus;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Contracts;
using MiniBus.Core.Persistence;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;
using MiniBus.DeliveryBenchmark;

internal sealed record Delivery(string Run, int Index) : ICommand;

internal enum Load { Warmup, Steady, Burst, Fault }

internal sealed class Workload(Load load, int workers, bool shared, bool durable)
{
    public const string Queue = "billing-queue";
    private readonly string run = Guid.NewGuid().ToString("N");
    private readonly int count = load == Load.Warmup ? 5 : 100;

    public async Task<string> RunAsync(MiniBusSqlPersistenceOptions options, IAzureServiceBusSender sender,
        ServiceBusReceiver receiver, CancellationToken token)
    {
        var serializer = new SystemTextJsonMessageSerializer();
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<Delivery>(Queue);
        var injectFaults = load == Load.Fault;
        var faults = new FaultSender(sender, injectFaults);
        var transport = new AzureServiceBusTransportDispatcher(routes, new AzureServiceBusMessageFactory(serializer), faults);
        var sessions = new SqlMiniBusPersistenceSessionFactory(options, serializer);
        var dispatcher = new SqlMiniBusOutboxDispatcher(
            new SqlMiniBusOutboxStore(options, new SqlOutboxOperationSerializer(serializer)), transport, options);
        await using var first = options.ConnectionFactory!();
        await using var second = options.ConnectionFactory!();
        await first.OpenAsync(token);
        await second.OpenAsync(token);
        var pool = Channel.CreateBounded<DbConnection>(2);
        pool.Writer.TryWrite(first);
        pool.Writer.TryWrite(second);
        var consumer = new Consumer(run, shared, count, sessions, serializer, pool);
        var expected = count + (injectFaults ? 1 : 0);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = token };
        var settled = 0;
        var allocated = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        var interval = load == Load.Steady ? 20 : 0;
        var finishes = new double[count];

        async Task ProduceAsync(int index, CancellationToken ct)
        {
            var delivery = new Delivery(run, index);
            var id = $"{run}-{index}";
            var headers = new Dictionary<string, string> { ["BenchmarkIndex"] = index.ToString() };
            if (durable)
            {
                await using var session = await sessions.CreateAsync(ct);
                var input = new MiniBusInboxMessage("Producer", id, new Dictionary<string, string>(), DateTimeOffset.UtcNow);
                if (!await session.TryBeginAsync(input, ct))
                {
                    throw new InvalidOperationException("Repeated producer input.");
                }
                await session.CommitAsync(input, [
                    new MiniBusOutboxOperation(MiniBusOutboxOperationKind.Send, delivery, typeof(Delivery), headers, null)
                ], ct);
                return;
            }

            headers[MiniBusHeaderNames.MessageId] = id;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await transport.SendAsync(delivery, headers, ct);
                    return;
                }
                catch (InjectedFailure) when (attempt == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                }
            }
        }

        async Task DrainAsync()
        {
            var sent = 0;
            while (sent < count)
            {
                sent += await dispatcher.DispatchPendingAsync(token);
                if (sent < count)
                {
                    await Task.Delay(5, token);
                }
            }
        }

        async ValueTask ConsumeAsync(int _, CancellationToken ct)
        {
            while (true)
            {
                try
                {
                    var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(35), ct)
                        ?? throw new TimeoutException("Missing delivery.");
                    var index = await consumer.ApplyAsync(message, ct);
                    await receiver.CompleteMessageAsync(message, ct);
                    Interlocked.Increment(ref settled);
                    Interlocked.CompareExchange(ref finishes[index], clock.Elapsed.TotalMilliseconds, 0);
                    return;
                }
                catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessageLockLost)
                {
                    Interlocked.Increment(ref consumer.LockLosses);
                }
            }
        }

        var receiving = Parallel.ForEachAsync(Enumerable.Range(0, expected), parallel, ConsumeAsync);
        var draining = durable ? DrainAsync() : Task.CompletedTask;
        // Offered arrival times include waiting for a free producer worker.
        var producing = Parallel.ForEachAsync(Enumerable.Range(0, count), parallel, async (i, ct) =>
        {
            var delay = interval * i - clock.Elapsed.TotalMilliseconds;
            if (delay > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(delay), ct);
            }
            await ProduceAsync(i, ct);
        });
        await Task.WhenAll(producing, draining, receiving);
        clock.Stop();
        var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
        faults.Verify(settled);
        var duplicateEffects = await consumer.VerifyAndCountDuplicateEffectsAsync(options, injectFaults, token);
        var latency = finishes.Select((end, i) => end - i * interval).Order().ToArray();
        double Percentile(int p) => Math.Round(latency[(int)Math.Ceiling(count * p / 100d) - 1], 2);
        return JsonSerializer.Serialize(new
        {
            load = load.ToString().ToLowerInvariant(), workers, keys = shared ? "shared" : "unique", path = durable ? "outbox" : "direct",
            count, p50Ms = Percentile(50), p95Ms = Percentile(95), p99Ms = Percentile(99),
            perSecond = Math.Round(count / clock.Elapsed.TotalSeconds, 2), bytesPerOperation = bytes / count,
            consumer.PoolWaits, consumer.PoolWaitMs, consumer.Retries, consumer.Duplicates,
            consumer.LockLosses, duplicateEffects, recoveryMs = Math.Round(clock.Elapsed.TotalMilliseconds - (count - 1) * interval, 2)
        }, JsonSerializerOptions.Web);
    }
}
