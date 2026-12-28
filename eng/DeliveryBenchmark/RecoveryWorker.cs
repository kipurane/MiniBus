using Azure.Messaging.ServiceBus;
using Microsoft.Data.SqlClient;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;

internal sealed class RecoveryWorker(MiniBusSqlPersistenceOptions options, ServiceBusClient client)
{
    private readonly SystemTextJsonMessageSerializer serializer = new();

    public async Task RunAsync(string role)
    {
        switch (role)
        {
            case "before":
            case "after":
            case "redelivery":
            case "downstream":
                await ReceiveAsync(role);
                break;
            case "reclaim":
                Pause("ready");
                await DispatchAsync(false);
                break;
            case "pause":
            case "dispatch":
                await DispatchAsync(role == "pause");
                break;
            case "saga":
                await UpdateSagaAsync();
                break;
            default:
                throw new ArgumentException(role);
        }
    }

    private static void Pause(string state)
    {
        Console.WriteLine(state);
        if (Console.ReadLine() != "continue")
            throw new EndOfStreamException();
    }

    private async Task ReceiveAsync(string role)
    {
        var downstream = role == "downstream";
        var endpoint = downstream ? "Inventory" : "Billing";
        await using var receiver = client.CreateReceiver(downstream ? "inventory-queue" : Workload.Queue);
        var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(90))
            ?? throw new TimeoutException("Missing " + role);
        var input = new MiniBusInboxMessage(endpoint, message.MessageId, new Dictionary<string, string>(), DateTimeOffset.UtcNow);
        var factory = new SqlMiniBusPersistenceSessionFactory(options, serializer);
        await using var connection = (SqlConnection)options.ConnectionFactory!();
        await connection.OpenAsync();
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        await using var session = factory.CreateForTransaction(connection, transaction);
        Console.WriteLine($"{connection.ServerProcessId} {message.SequenceNumber} {message.MessageId}");
        var applied = await session.TryBeginAsync(input);
        if (applied)
        {
            await using var effect = new SqlCommand("INSERT Effects VALUES (@endpoint, @id)", connection, transaction);
            effect.Parameters.AddWithValue("@endpoint", endpoint);
            effect.Parameters.AddWithValue("@id", message.MessageId);
            await effect.ExecuteNonQueryAsync();
            await session.CommitAsync(input, downstream ? [] : [
                new MiniBusOutboxOperation(MiniBusOutboxOperationKind.Send, new Delivery("order", 1),
                    typeof(Delivery), new Dictionary<string, string>(), null)
            ]);
            if (role == "before")
                Pause("prepared");
            await transaction.CommitAsync();
            if (role == "after")
                Pause("committed");
        }
        else
        {
            await transaction.RollbackAsync();
        }
        await receiver.CompleteMessageAsync(message);
        Console.WriteLine(applied ? "applied" : "duplicate");
    }

    private async Task UpdateSagaAsync()
    {
        var sagas = new SqlSagaPersistence(options, new SqlSagaDataSerializer(serializer));
        var record = await sagas.LoadAsync<Counter>("order");
        Pause(record?.Version ?? "missing");
        try
        {
            if (record is null)
                await sagas.CreateAsync(new Counter { CorrelationId = "order", Effects = 1 });
            else
            {
                record.Data.Effects++;
                await sagas.SaveAsync(record.Data, record.Version);
            }
            Console.WriteLine("saved");
        }
        catch (SagaPersistenceException ex) when (record is null
            ? ex.InnerException is SqlException { Number: 2601 or 2627 }
            : ex.Message.Contains("stale version", StringComparison.Ordinal))
        {
            Console.WriteLine("conflict");
        }
    }

    private async Task DispatchAsync(bool pause)
    {
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<Delivery>("inventory-queue");
        await using var sender = new AzureServiceBusSender(client);
        var transport = new AzureServiceBusTransportDispatcher(routes, new AzureServiceBusMessageFactory(serializer),
            pause ? new PausingSender(sender) : sender);
        var dispatcher = new SqlMiniBusOutboxDispatcher(
            new SqlMiniBusOutboxStore(options, new SqlOutboxOperationSerializer(serializer)), transport, options);
        Console.WriteLine(await dispatcher.DispatchPendingAsync());
    }

    private sealed class PausingSender(IAzureServiceBusSender sender) : IAzureServiceBusSender
    {
        public async Task SendAsync(string destination, ServiceBusMessage message, CancellationToken cancellationToken)
        {
            await sender.SendAsync(destination, message, cancellationToken);
            Pause("accepted " + message.MessageId);
        }

        public Task<long> ScheduleAsync(string destination, ServiceBusMessage message,
            DateTimeOffset scheduledEnqueueTime, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
