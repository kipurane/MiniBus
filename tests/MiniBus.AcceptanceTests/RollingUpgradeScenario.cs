using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureFunctions.Settlement;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;
using MiniBus.Persistence.Sql.DependencyInjection;
using Upgrade.State;
using V1 = Upgrade.V1;
using V2 = Upgrade.V2;
using Database = MiniBus.AcceptanceTests.SqlBackedReferenceSolutionAcceptanceTests.SqlServerTestDatabase;

namespace MiniBus.AcceptanceTests;

internal static class RollingUpgradeScenario
{
    private const string Queue = "batch-test-queue";
    private const string Identity = "billing.apply-installment";

    public static async Task RunAsync(string bus, string sql, TimeSpan timeout, CancellationToken token)
    {
        var run = Guid.NewGuid().ToString("N");
        string[] ids = [run + "-a", run + "-b"];
        await using var db = new Database(sql, $"MiniBusAcceptance_{run}");
        await db.ApplySchemaAsync();
        var invoices = $"[{db.SchemaName}].Invoices";
        await db.ExecuteNonQueryAsync($"CREATE TABLE {invoices} (Id nvarchar(100), Amount int);");
        await using var client = new ServiceBusClient(bus);
        await using var sender = client.CreateSender(Queue);
        await using var receiver = client.CreateReceiver(Queue);
        await using var old = Worker<V1.Installment>(db, client, OldRegistry(), sql => new V1.Writer(sql, db.SchemaName));
        foreach (var id in ids)
        {
            var seed = new ServiceBusMessage(BinaryData.FromObjectAsJson(new { id, amount = 1 })) { MessageId = id };
            seed.ApplicationProperties["MiniBus.MessageType"] = Identity;
            await sender.SendMessageAsync(seed, token);
        }

        var initial = await ReceivePairAsync();
        foreach (var message in initial)
            await ProcessAsync(old, message);

        var sagaIds = await AssertInvoiceStateAsync(steps: 1, total: 1, pending: 2);
        await db.ExecuteNonQueryAsync($"ALTER TABLE {invoices} ADD Source nvarchar(20) NULL;");
        ServiceBusReceivedMessage processedByV2;
        await using (var current = Worker<V2.Installment>(db, client, CurrentRegistry(), sql => new V2.Writer(sql, db.SchemaName)))
        {
            await DispatchAsync(current);
            var mixed = await ReceivePairAsync();
            processedByV2 = mixed[0];
            await Task.WhenAll(ProcessAsync(current, mixed[0]), ProcessAsync(old, mixed[1]));
            Assert.Equal(sagaIds, await AssertInvoiceStateAsync(steps: 2, total: 3, pending: 2));

            // Redeliver both committed inputs to the opposite revision before draining their outputs.
            foreach (var message in mixed)
                await sender.SendMessageAsync(new ServiceBusMessage(message), token);
            var duplicates = await ReceivePairAsync();
            Assert.Equal(mixed.Select(m => m.MessageId), duplicates.Select(m => m.MessageId));
            await Task.WhenAll(ProcessAsync(old, duplicates[0]), ProcessAsync(current, duplicates[1]));
            Assert.Equal(sagaIds, await AssertInvoiceStateAsync(steps: 2, total: 3, pending: 2));
        }

        // Confirm rollback still recognizes the input committed by the retired worker.
        await sender.SendMessageAsync(new ServiceBusMessage(processedByV2), token);
        var replay = await receiver.ReceiveMessageAsync(timeout, token);
        Assert.NotNull(replay);
        Assert.Equal(processedByV2.MessageId, replay.MessageId);
        await ProcessAsync(old, replay);
        Assert.Equal(sagaIds, await AssertInvoiceStateAsync(steps: 2, total: 3, pending: 2));

        await DispatchAsync(old);
        var remaining = await ReceivePairAsync();
        Assert.Equal("mobile", remaining[0].Body.ToObjectFromJson<V2.Installment>(JsonSerializerOptions.Web)!.Source);
        foreach (var message in remaining)
            await ProcessAsync(old, message);
        Assert.Equal(sagaIds, await AssertInvoiceStateAsync(steps: 3, total: 7, pending: 0));
        Assert.Equal(0, await old.GetRequiredService<SqlMiniBusOutboxDispatcher>().DispatchPendingAsync(token));

        async Task<ServiceBusReceivedMessage[]> ReceivePairAsync()
        {
            var deliveries = new Dictionary<string, ServiceBusReceivedMessage>();
            for (var i = 0; i < ids.Length; i++)
            {
                var message = await receiver.ReceiveMessageAsync(timeout, token);
                Assert.NotNull(message);
                Assert.Equal(Identity, message.ApplicationProperties["MiniBus.MessageType"]);
                var id = message.Body.ToObjectFromJson<V1.Installment>(JsonSerializerOptions.Web)!.Id;
                Assert.Contains(id, ids);
                deliveries.Add(id, message);
            }
            return ids.Select(id => deliveries[id]).ToArray();
        }

        async Task ProcessAsync(ServiceProvider worker, ServiceBusReceivedMessage message)
        {
            var actions = new Settlement(receiver);
            await worker.GetRequiredService<MiniBusProcessor>().ProcessAsync(message, actions, token);
            Assert.Same(message, actions.Completed);
        }

        async Task DispatchAsync(ServiceProvider worker)
        {
            Assert.Equal(2, await worker.GetRequiredService<SqlMiniBusOutboxDispatcher>().DispatchPendingAsync(token));
            Assert.Equal(0, await db.CountPendingOutboxRowsAsync());
        }

        async Task<Guid[]> AssertInvoiceStateAsync(int steps, int total, int pending)
        {
            Assert.Equal(2 * steps, await db.CountRowsAsync(db.InboxTableName));
            Assert.Equal(pending, await db.CountPendingOutboxRowsAsync());
            Assert.Equal(2 * (steps - 1), await db.CountDispatchedOutboxRowsAsync());
            Assert.Equal(new[] { ReleasedKey, ReleasedKey },
                await db.QueryStringsAsync($"SELECT DataType FROM {db.SagaTableName}"));
            var rows = await db.QueryStringsAsync($"SELECT CONCAT(Id, '/', Amount) FROM {invoices} ORDER BY Id, Amount");
            Assert.Equal(ids.SelectMany(id => Enumerable.Range(0, steps).Select(i => $"{id}/{1 << i}")), rows);
            if (steps > 1)
                Assert.Equal([ids[0]], await db.QueryStringsAsync($"SELECT Id FROM {invoices} WHERE Source = 'legacy'"));

            var keys = new List<Guid>();
            foreach (var id in ids)
            {
                var saga = await old.GetRequiredService<ISagaPersistence>().LoadAsync<Balance>(id, token);
                Assert.NotNull(saga);
                Assert.Equal(total, saga.Data.Total);
                Assert.NotEqual(Guid.Empty, saga.Data.Id);
                keys.Add(saga.Data.Id);
            }
            Assert.NotEqual(keys[0], keys[1]);
            return keys.ToArray();
        }
    }

    internal const string ReleasedKey =
        "Upgrade.State.Balance, Upgrade.State, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";

    internal static SagaRegistry OldRegistry()
    {
        var registry = new SagaRegistry();
        registry.Register<V1.InvoiceSaga, Balance>();
        return registry;
    }

    internal static SagaRegistry CurrentRegistry()
    {
        var registry = new SagaRegistry();
        registry.Register<V2.InvoiceSaga, Balance>();
        return registry;
    }

    private static ServiceProvider Worker<T>(Database db, ServiceBusClient client, SagaRegistry registry,
        Func<ISqlMiniBusCommandFactory, IHandleMessages<T>> writer) where T : class, ICommand
    {
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<T>(Queue);
        return new ServiceCollection()
            .AddMiniBusAzureFunctions(options =>
            {
                options.EndpointName = Queue;
                options.EnableSagas = true;
                options.MessageIdentities.Map<T>(Identity);
            })
            .AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>()
            .AddSingleton(registry)
            .AddSingleton<SagaInvoker>()
            .AddSingleton(routes)
            .AddSingleton<AzureServiceBusMessageFactory>()
            .AddSingleton<IAzureServiceBusSender>(_ => new AzureServiceBusSender(client))
            .AddSingleton<IMiniBusOutboxDispatcher, AzureServiceBusTransportDispatcher>()
            .AddMiniBusSqlPersistence(db.ConnectionString, options => options.SchemaName = db.SchemaName)
            .AddScoped(scope => writer(scope.GetRequiredService<ISqlMiniBusCommandFactory>()))
            .BuildServiceProvider(validateScopes: true);
    }

    private sealed class Settlement(ServiceBusReceiver receiver) : IMiniBusMessageActions
    {
        public ServiceBusReceivedMessage? Completed { get; private set; }

        public async Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            await receiver.CompleteMessageAsync(message, cancellationToken);
            Completed = message;
        }

        public Task DeadLetterMessageAsync(ServiceBusReceivedMessage message, string deadLetterReason,
            string? deadLetterErrorDescription = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException($"{deadLetterReason} {deadLetterErrorDescription}");
    }
}
