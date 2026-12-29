extern alias DispatcherApp;

using System.Diagnostics;
using System.Reflection;
using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniBus.AzureFunctions.SourceGenerators.Declarations;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Context;
using MiniBus.Core.Handlers;
using MiniBusHeaderNames = MiniBus.Core.Headers.MiniBusHeaderNames;
using MiniBus.Core.Serialization;
using MiniBus.DeliveryBenchmark;
using MiniBus.Samples.Billing.FunctionApp;
using MiniBus.Samples.Billing.FunctionApp.Handlers;
using MiniBus.Samples.Contracts.Billing;
using MiniBus.Samples.Contracts.Inventory;
using Database = MiniBus.AcceptanceTests.SqlBackedReferenceSolutionAcceptanceTests.SqlServerTestDatabase;
using Dispatcher = DispatcherApp::MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp.BillingOutboxDispatcherFunction;

[assembly: MiniBusSourceGeneratedServiceBusQueueFunction("PipelineInput", BillingTopology.InputQueue, BillingTopology.ServiceBusConnectionSetting)]
[assembly: MiniBusSourceGeneratedServiceBusTopicFunction("PipelineEvents", BillingTopology.EventsTopic, BillingTopology.BillingSubscription, BillingTopology.ServiceBusConnectionSetting)]

namespace MiniBus.AcceptanceTests;

internal enum PipelineLoad
{
    Steady,
    Burst,
    Fault
}

internal static class BillingPipelineScenario
{
    private const int Count = 100;

    public static async Task RunAsync(PipelineLoad load, string bus, string sql, TimeSpan timeout, CancellationToken token)
    {
        var run = Guid.NewGuid().ToString("N");
        var invoices = Enumerable.Range(0, Count).Select(i => $"{run}-{i}").ToArray();
        var fault = load == PipelineLoad.Fault;
        await using var database = new Database(sql, $"MiniBusAcceptance_{run}");
        await database.ApplySchemaAsync();
        var configuration = ReferenceSolutionAcceptanceTests.CreateBillingConfiguration(bus, sql, database.SchemaName);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddBillingMiniBus(configuration);
        var attempts = new Dictionary<string, int>();
        services.Replace(ServiceDescriptor.Transient<IHandleMessages<CreateInvoice>>(provider =>
            new ObservedHandler(ActivatorUtilities.CreateInstance<CreateInvoiceHandler>(provider), attempts,
                fault ? invoices[0] : null)));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var timer = ActivatorUtilities.CreateInstance<Dispatcher>(provider);
        var input = Trigger(provider, "PipelineInput");
        var events = Trigger(provider, "PipelineEvents");

        await using var client = new ServiceBusClient(bus);
        await using var sender = new AzureServiceBusSender(client);
        var producer = new FaultSender(sender, fault);
        await using var commands = client.CreateReceiver(BillingTopology.InputQueue);
        await OfferAsync(producer, invoices, load, token);
        var actions = new CompletionActions(commands);
        var expected = invoices.ToList();
        if (fault)
        {
            expected.Add(invoices[1]);
        }
        while (expected.Count > 0)
        {
            var message = await ReceiveAsync(commands, expected);
            Assert.True(expected.Remove(message.MessageId), $"Unexpected command {message.MessageId}");
            var completed = actions.Completed;
            await input(message, actions, token);
            Assert.Equal(completed + 1, actions.Completed);

            // Check both settlements so a dropped original cannot hide behind its replay.
            if (fault && message.MessageId == invoices[1])
            {
                Assert.Equal(1, attempts[invoices[1]]);
                var pending = await database.QueryStringsAsync(
                    $"SELECT IncomingMessageId FROM {database.OutboxTableName} WHERE DispatchedUtc IS NULL");
                Assert.Equal(3, pending.Count(id => id == invoices[1]));
                var committed = await database.QueryStringsAsync($"SELECT MessageId FROM {database.InboxTableName}");
                Assert.Single(committed, id => id == invoices[1]);
            }
        }
        producer.Verify(actions.Completed);
        Assert.Null(await commands.PeekMessageAsync(cancellationToken: token));
        Assert.Equal(Count, attempts.Count);
        foreach (var id in invoices)
        {
            Assert.Equal(fault && id == invoices[0] ? 2 : 1, attempts[id]);
        }
        Assert.Equal(Count, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(3 * Count, await database.CountPendingOutboxRowsAsync());
        Assert.Equal(0, await database.CountDispatchedOutboxRowsAsync());

        await timer.Run(new TimerInfo { IsPastDue = fault }, token);
        Assert.Equal(0, await database.CountPendingOutboxRowsAsync());
        Assert.Equal(3 * Count, await database.CountDispatchedOutboxRowsAsync());

        await CheckEffectsAsync(BillingTopology.ReceiptsQueue, m => Read<SendInvoiceReceipt>(m).InvoiceId);
        await CheckEffectsAsync(BillingTopology.InventoryQueue, m => Read<ReserveInventory>(m).InvoiceId);

        await using var subscription = client.CreateReceiver(BillingTopology.EventsTopic, BillingTopology.BillingSubscription);
        var eventActions = new CompletionActions(subscription);
        var outstanding = invoices.ToHashSet();
        while (outstanding.Count > 0)
        {
            var message = await ReceiveAsync(subscription, outstanding);
            Assert.True(outstanding.Remove(Read<InvoiceCreated>(message).InvoiceId));
            await events(message, eventActions, token);
        }
        Assert.Equal(Count, eventActions.Completed);
        Assert.Null(await subscription.PeekMessageAsync(cancellationToken: token));
        Assert.Equal(2 * Count, await database.CountRowsAsync(database.InboxTableName));
        var sagas = await database.QueryStringsAsync($"SELECT CorrelationId FROM {database.SagaTableName}");
        Assert.Equal(invoices.Order(), sagas.Order());
        Assert.Equal(Count, await database.CountPendingOutboxRowsAsync());
        await timer.Run(new TimerInfo(), token);
        Assert.Equal(0, await database.CountPendingOutboxRowsAsync());
        Assert.Equal(4 * Count, await database.CountDispatchedOutboxRowsAsync());

        var timeouts = await database.QueryStringsAsync($"""
            SELECT JSON_VALUE(CONVERT(varchar(max), Body), '$.invoiceId')
            FROM {database.OutboxTableName}
            WHERE OperationKind = 'Schedule' AND DueTime IS NOT NULL AND DispatchedUtc IS NOT NULL
            """);
        Assert.Equal(invoices.Order(), timeouts.Order());

        async Task<ServiceBusReceivedMessage> ReceiveAsync(
            ServiceBusReceiver receiver, IReadOnlyCollection<string> remaining)
        {
            var wait = Stopwatch.StartNew();
            for (var window = timeout; window > TimeSpan.Zero; window = timeout - wait.Elapsed)
            {
                var message = await receiver.ReceiveMessageAsync(window, token);
                if (message is not null)
                {
                    return message;
                }
            }

            throw new TimeoutException(
                $"{receiver.EntityPath} missing {remaining.Count} deliveries including {remaining.First()}.");
        }

        async Task CheckEffectsAsync(string queue, Func<ServiceBusReceivedMessage, string> invoiceId)
        {
            await using var receiver = client.CreateReceiver(queue);
            var remaining = invoices.ToHashSet();
            while (remaining.Count > 0)
            {
                var message = await ReceiveAsync(receiver, remaining);
                var id = invoiceId(message);
                Assert.True(remaining.Remove(id), $"Unexpected invoice {id} on {queue}");
                await receiver.CompleteMessageAsync(message, token);
            }
            Assert.Null(await receiver.PeekMessageAsync(cancellationToken: token));
        }
    }

    private static T Read<T>(ServiceBusReceivedMessage message) =>
        (T)new SystemTextJsonMessageSerializer().Deserialize(message.Body, typeof(T));

    private static async Task OfferAsync(FaultSender producer, string[] invoices, PipelineLoad load, CancellationToken token)
    {
        var factory = new AzureServiceBusMessageFactory(new SystemTextJsonMessageSerializer());
        var customer = new string('x', 1024);
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < invoices.Length; i++)
        {
            var delay = i * 20 - clock.Elapsed.TotalMilliseconds;
            if (load == PipelineLoad.Steady && delay > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(delay), token);
            }
            var invoice = new CreateInvoice(invoices[i], customer, 42m);
            var headers = new Dictionary<string, string>
            {
                [MiniBusHeaderNames.MessageId] = invoices[i],
                [MiniBusHeaderNames.CorrelationId] = invoices[i],
                ["BenchmarkIndex"] = i.ToString(System.Globalization.CultureInfo.InvariantCulture)
            };
            async Task SendAsync() => await producer.SendAsync(BillingTopology.InputQueue,
                await factory.CreateMessageAsync(invoice, typeof(CreateInvoice), headers, token), token);
            try
            {
                await SendAsync();
            }
            catch (InjectedFailure)
            {
                await Task.Delay(1000, token);
                await SendAsync();
            }
        }
    }

    private delegate Task InvokeTrigger(ServiceBusReceivedMessage message, ServiceBusMessageActions actions, CancellationToken token);

    private static InvokeTrigger Trigger(IServiceProvider provider, string name)
    {
        var method = typeof(BillingPipelineScenario).Assembly.GetTypes()
            .Where(type => type.Namespace == "MiniBus.AzureFunctions.__Generated")
            .Select(type => type.GetMethod("RunAsync"))
            .Single(method => method?.GetCustomAttribute<FunctionAttribute>()?.Name == name)!;
        return method.CreateDelegate<InvokeTrigger>(ActivatorUtilities.CreateInstance(provider, method.DeclaringType!));
    }

    private sealed class CompletionActions(ServiceBusReceiver receiver) : ServiceBusMessageActions
    {
        public int Completed { get; private set; }

        public override async Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            await receiver.CompleteMessageAsync(message, cancellationToken);
            Completed++;
        }
    }

    private sealed class ObservedHandler(CreateInvoiceHandler handler, Dictionary<string, int> attempts, string? failOnce)
        : IHandleMessages<CreateInvoice>
    {
        public async Task Handle(CreateInvoice message, MiniBusContext context, CancellationToken cancellationToken)
        {
            var id = message.InvoiceId;
            attempts[id] = attempts.GetValueOrDefault(id) + 1;
            await handler.Handle(message, context, cancellationToken);
            if (id == failOnce && attempts[id] == 1)
            {
                throw new InjectedFailure();
            }
        }
    }
}
