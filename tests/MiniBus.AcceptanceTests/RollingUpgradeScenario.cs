using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureFunctions.Settlement;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;
using MiniBus.Persistence.Sql.DependencyInjection;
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
        await using var old = Worker<V1>(db, client, amount => new V1(amount.Id, amount.Amount * 2));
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
        await using (var current = Worker<V2>(db, client, amount => new V2(amount.Id, amount.Amount * 2, "mobile")))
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
        Assert.Equal("mobile", remaining[0].Body.ToObjectFromJson<V2>(JsonSerializerOptions.Web)!.Source);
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
                var id = message.Body.ToObjectFromJson<V1>(JsonSerializerOptions.Web)!.Id;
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
            Assert.Equal(2, await db.CountRowsAsync(db.SagaTableName));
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
                keys.Add(saga.Data.Id);
            }
            return keys.ToArray();
        }
    }

    private static ServiceProvider Worker<T>(Database db, ServiceBusClient client, Func<T, T> next)
        where T : class, IInstallment
    {
        var registry = new SagaRegistry();
        registry.Register<InvoiceSaga<T>, Balance>();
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
            .AddScoped<IHandleMessages<T>>(scope => new Writer<T>(
                scope.GetRequiredService<ISqlMiniBusCommandFactory>(), db.SchemaName, next))
            .BuildServiceProvider(validateScopes: true);
    }

    private interface IInstallment : ICommand
    {
        string Id { get; }
        int Amount { get; }
    }

    private sealed record V1(string Id, int Amount) : IInstallment;
    private sealed record V2(string Id, int Amount, string? Source) : IInstallment;

    private sealed class Writer<T>(ISqlMiniBusCommandFactory sql, string schema, Func<T, T> next)
        : IHandleMessages<T> where T : class, IInstallment
    {
        public async Task Handle(T message, MiniBusContext context, CancellationToken cancellationToken)
        {
            await using var command = sql.CreateCommand();
            if (message is V2 current)
            {
                command.CommandText = $"INSERT INTO [{schema}].Invoices (Id, Amount, Source) VALUES (@id, @amount, @source)";
                command.Parameters.Add(new SqlParameter("@source", current.Source ?? "legacy"));
            }
            else
            {
                command.CommandText = $"INSERT INTO [{schema}].Invoices (Id, Amount) VALUES (@id, @amount)";
            }
            command.Parameters.Add(new SqlParameter("@id", message.Id));
            command.Parameters.Add(new SqlParameter("@amount", message.Amount));
            await command.ExecuteNonQueryAsync(cancellationToken);
            if (message.Amount < 4)
                await context.Send(next(message), cancellationToken);
        }
    }

    private sealed class Balance : ISagaData
    {
        public Guid Id { get; set; }
        public string CorrelationId { get; set; } = "";
        public bool IsCompleted { get; set; }
        public int Total { get; set; }
    }

    private sealed class InvoiceSaga<T> : MiniBusSaga<Balance>, IHandleSagaMessages<T> where T : class, IInstallment
    {
        public override void ConfigureHowToFindSaga(SagaMapper<Balance> mapper) =>
            mapper.StartsWith<T>(message => message.Id);

        public Task Handle(T message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Data.Total += message.Amount;
            return Task.CompletedTask;
        }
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
