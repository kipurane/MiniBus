using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Data.SqlClient;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;

namespace MiniBus.HostedDelivery;

public sealed class Consumer
{
    private static readonly SemaphoreSlim Pool = new(2, 2);
    private static readonly SystemTextJsonMessageSerializer Serializer = new();
    private static readonly SqlMiniBusPersistenceSessionFactory Sessions = new(Settings.Options(), Serializer);
    private static readonly Lazy<BlobContainerClient> Blobs = new(() =>
        new BlobContainerClient(Settings.Read("AzureWebJobsStorage"), "minibus-benchmark",
            new BlobClientOptions(BlobClientOptions.ServiceVersion.V2024_11_04)));

    [Function("MeasureDelivery")]
    public async Task RunAsync(
        [ServiceBusTrigger("%BenchmarkQueue%", Connection = "BenchmarkBus", AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message, ServiceBusMessageActions actions, CancellationToken token)
    {
        var delivery = (Delivery)Serializer.Deserialize(message.Body, typeof(Delivery));
        if (delivery.Run == Guid.Empty || delivery.Item is < 0 or >= 100 ||
            delivery.DelayMs is not (0 or 100) || delivery.Payload.Length is not (1024 or 65536))
        {
            throw new InvalidOperationException("Unexpected benchmark input.");
        }

        var wait = Stopwatch.StartNew();
        await Pool.WaitAsync(token);
        wait.Stop();
        bool applied;
        double openMs;
        double transactionMs;
        try
        {
            await using var connection = new SqlConnection(Settings.Read("BenchmarkSql"));
            var clock = Stopwatch.StartNew();
            await connection.OpenAsync(token);
            openMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            applied = await ApplyAsync(connection, message.MessageId, delivery, token);
            transactionMs = clock.Elapsed.TotalMilliseconds;
        }
        finally
        {
            Pool.Release();
        }

        await actions.CompleteMessageAsync(message, token);
        await using var evidence = new SqlConnection(Settings.Read("BenchmarkSql"));
        await evidence.OpenAsync(token);
        await using var insert = new SqlCommand("""
            INSERT dbo.BenchmarkReceipts (RunId, Item, Applied, Instance, TransactionMs, SlotWaitMs, OpenMs)
            VALUES (@run, @item, @applied, @instance, @transaction, @wait, @open)
            """, evidence);
        insert.Parameters.AddWithValue("@run", delivery.Run);
        insert.Parameters.AddWithValue("@item", delivery.Item);
        insert.Parameters.AddWithValue("@applied", applied);
        insert.Parameters.AddWithValue("@instance", Scenario.InstanceName(
            Environment.GetEnvironmentVariable("WEBSITE_INSTANCE_ID"), Environment.MachineName));
        insert.Parameters.AddWithValue("@transaction", transactionMs);
        insert.Parameters.AddWithValue("@wait", wait.Elapsed.TotalMilliseconds);
        insert.Parameters.AddWithValue("@open", openMs);
        await insert.ExecuteNonQueryAsync(token);
    }

    private static async Task<bool> ApplyAsync(SqlConnection connection, string id, Delivery delivery, CancellationToken token)
    {
        var input = new MiniBusInboxMessage("HostedConsumer", id, new Dictionary<string, string>(), DateTimeOffset.UtcNow);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var transaction = await connection.BeginTransactionAsync(token);
                await using var session = Sessions.CreateForTransaction(connection, transaction);
                if (!await session.TryBeginAsync(input, token))
                {
                    return false;
                }
                var sagas = (ISagaPersistence)session;
                var record = await sagas.LoadAsync<Counter>(delivery.Key, token);
                await Task.Delay(delivery.DelayMs, token);
                if (delivery.Blob)
                {
                    await Blobs.Value.CreateIfNotExistsAsync(cancellationToken: token);
                    var blob = Blobs.Value.GetBlobClient($"{delivery.Run:N}/{delivery.Item}");
                    await blob.UploadAsync(new BinaryData(delivery.Payload), overwrite: true, cancellationToken: token);
                    if ((await blob.DownloadContentAsync(token)).Value.Content.ToString() != delivery.Payload)
                    {
                        throw new InvalidOperationException("Blob round trip failed.");
                    }
                }
                if (record is null)
                {
                    await sagas.CreateAsync(new Counter { CorrelationId = delivery.Key, Effects = 1 }, token);
                }
                else
                {
                    record.Data.Effects++;
                    await sagas.SaveAsync(record.Data, record.Version, token);
                }
                await session.CommitAsync(input, [], token);
                await transaction.CommitAsync(token);
                return true;
            }
            catch (SagaPersistenceException) when (attempt < 50)
            {
                // Retry from a fresh transaction after a concurrent saga update.
            }
        }
    }
}
