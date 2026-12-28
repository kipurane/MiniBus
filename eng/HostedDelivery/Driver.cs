using System.Diagnostics;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Data.SqlClient;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Contracts;
using MiniBus.Core.Persistence;
using MiniBus.Core.Serialization;
using MiniBus.DeliveryBenchmark;
using MiniBus.Persistence.Sql;

namespace MiniBus.HostedDelivery;

internal static class Driver
{
    public static async Task RunAsync(Scenario scenario, CancellationToken token)
    {
        Settings.Validate(scenario.Plan);
        var run = Guid.NewGuid();
        var endpoint = run.ToString("N");
        var options = Settings.Options(endpoint);
        var serializer = new SystemTextJsonMessageSerializer();
        var sessions = new SqlMiniBusPersistenceSessionFactory(options, serializer);
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<Delivery>(Settings.Read("BenchmarkQueue"));
        await using var client = new ServiceBusClient(Settings.Read("BenchmarkBus"));
        await using var sender = new AzureServiceBusSender(client);
        var faults = new FaultSender(sender, scenario.Load == "fault");
        var transport = new AzureServiceBusTransportDispatcher(routes, new AzureServiceBusMessageFactory(serializer), faults);
        var dispatcher = new SqlMiniBusOutboxDispatcher(
            new SqlMiniBusOutboxStore(options, new SqlOutboxOperationSerializer(serializer)), transport, options);
        var payload = new string('x', scenario.PayloadBytes);
        var deliveries = Enumerable.Range(0, scenario.Count).Select(i =>
            new Delivery(run, i, scenario.Keys == "shared", scenario.DelayMs, scenario.Blob, payload)).ToArray();
        await using var evidence = new SqlConnection(Settings.Read("BenchmarkSql"));
        await evidence.OpenAsync(token);
        var receipts = new Dictionary<long, Receipt>();
        await ReadAsync(evidence, run, receipts, new Stopwatch(), token);
        var started = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();
        using var producerSlots = new SemaphoreSlim(2, 2);
        var timings = new System.Collections.Concurrent.ConcurrentBag<(double Slot, double Open, double Transaction)>();

        async ValueTask ProduceAsync(Delivery[] batch, CancellationToken ct)
        {
            var operations = new List<MiniBusOutboxOperation>();
            foreach (var delivery in batch)
            {
                var delay = delivery.Item * scenario.IntervalMs - clock.Elapsed.TotalMilliseconds;
                if (delay > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(delay), ct);
                }
                var headers = new Dictionary<string, string> { ["BenchmarkIndex"] = delivery.Item.ToString() };
                if (scenario.Path == "outbox")
                {
                    operations.Add(new(MiniBusOutboxOperationKind.Send, delivery, typeof(Delivery), headers, null));
                    continue;
                }
                headers[MiniBusHeaderNames.MessageId] = $"{run:N}-{delivery.Item}";
                try
                {
                    await transport.SendAsync(delivery, headers, ct);
                }
                catch (InjectedFailure)
                {
                    await Task.Delay(1000, ct);
                    await transport.SendAsync(delivery, headers, ct);
                }
            }
            if (operations.Count > 0)
            {
                var input = new MiniBusInboxMessage(endpoint, batch[0].Item.ToString(),
                    new Dictionary<string, string>(), DateTimeOffset.UtcNow);
                var wait = Stopwatch.StartNew();
                await producerSlots.WaitAsync(ct);
                wait.Stop();
                try
                {
                    var acquisition = Stopwatch.StartNew();
                    await using var session = await sessions.CreateAsync(ct);
                    acquisition.Stop();
                    var transaction = Stopwatch.StartNew();
                    if (!await session.TryBeginAsync(input, ct))
                    {
                        throw new InvalidOperationException("Repeated producer input.");
                    }
                    await session.CommitAsync(input, operations, ct);
                    timings.Add((wait.Elapsed.TotalMilliseconds, acquisition.Elapsed.TotalMilliseconds,
                        transaction.Elapsed.TotalMilliseconds));
                }
                finally
                {
                    producerSlots.Release();
                }
            }
        }

        async Task DrainAsync(CancellationToken ct)
        {
            var sent = 0;
            while (scenario.Path == "outbox" && sent < scenario.Count)
            {
                sent += await dispatcher.DispatchPendingAsync(ct);
                if (sent < scenario.Count)
                {
                    await Task.Delay(5, ct);
                }
            }
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = scenario.Workers, CancellationToken = lifetime.Token };
        var producing = Parallel.ForEachAsync(deliveries.Chunk(scenario.Batch), parallel, ProduceAsync);
        var draining = DrainAsync(lifetime.Token);
        try
        {
            while (!producing.IsCompletedSuccessfully || !draining.IsCompletedSuccessfully || receipts.Count < scenario.Expected)
            {
                if (producing.IsCompleted)
                {
                    await producing;
                }
                if (draining.IsCompleted)
                {
                    await draining;
                }
                await ReadAsync(evidence, run, receipts, clock, token);
                if (receipts.Count < scenario.Expected || !producing.IsCompleted || !draining.IsCompleted)
                {
                    await Task.Delay(50, token);
                }
            }
            await ReadAsync(evidence, run, receipts, clock, token);
        }
        catch
        {
            await lifetime.CancelAsync();
            await Task.WhenAll(producing, draining).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
        clock.Stop();
        faults.Verify(receipts.Count);
        var summary = scenario.Summarize(receipts.Values.ToArray(), clock.Elapsed.TotalMilliseconds);
        var sagas = new SqlSagaPersistence(options, new SqlSagaDataSerializer(serializer));
        foreach (var group in deliveries.GroupBy(d => d.Key))
        {
            var counter = await sagas.LoadAsync<Counter>(group.Key, token);
            if (counter?.Data.Effects != group.Count())
            {
                throw new InvalidOperationException("Unexpected persisted effect count.");
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            run, started, scenario, summary, producerTransactionMs = timings.Sum(t => t.Transaction),
            producerSlotWaitMs = timings.Sum(t => t.Slot), producerOpenMs = timings.Sum(t => t.Open)
        }, JsonSerializerOptions.Web));
    }

    private static async Task ReadAsync(SqlConnection connection, Guid run, Dictionary<long, Receipt> receipts,
        Stopwatch clock, CancellationToken token)
    {
        await using var command = new SqlCommand("""
            SELECT ReceiptId, Item, Applied, Instance, TransactionMs, SlotWaitMs, OpenMs
            FROM dbo.BenchmarkReceipts WHERE RunId = @run
            """, connection);
        command.Parameters.AddWithValue("@run", run);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            receipts.TryAdd(reader.GetInt64(0), new(reader.GetInt32(1), reader.GetBoolean(2), reader.GetString(3),
                reader.GetDouble(4), reader.GetDouble(5), reader.GetDouble(6), clock.Elapsed.TotalMilliseconds));
        }
    }
}
