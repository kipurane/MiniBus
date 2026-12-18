using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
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
using static MiniBus.AcceptanceTests.ReferenceSolutionAcceptanceTests;
using static MiniBus.AcceptanceTests.SqlBackedReferenceSolutionAcceptanceTests;

namespace MiniBus.AcceptanceTests;

public sealed class ContractCompatibilityTests
{
    // Keep these v1 inputs independent of the current writer and header constants.
    private const string LegacyName = "Legacy.SubmitOrder, Legacy.Contracts";
    private const string OrderV1 = """{"orderId":"A17","quantity":3,"legacySource":"web"}""";
    private const string HeadersV1 = """
        {"MiniBus.MessageType":"Legacy.SubmitOrder, Legacy.Contracts",
         "MiniBus.EnclosedMessageTypes":"Legacy.SubmitOrder, Legacy.Contracts"}
        """;
    private const string SagaV1 = """
        {"id":"bc622e46-76c8-4083-a0ae-342cc5edf844","correlationId":"A17",
         "isCompleted":false,"reserved":2,"legacySource":"web"}
        """;

    [Fact]
    public async Task ProcessAsync_QueuedAliasBindsEarlierJsonToCurrentContract()
    {
        var receiver = new Receiver();
        using var provider = Consumer(receiver);
        await VerifyDeliveryAsync(provider, Queued(OrderV1), receiver);
    }

    [Fact]
    public async Task ProcessAsync_QueuedAliasCannotConvertAnObjectToAQuantity()
    {
        var receiver = new Receiver();
        using var provider = Consumer(receiver);
        var message = Queued("""{"orderId":"A17","quantity":{"units":3}}""");
        var actions = new RecordingMessageActions();

        await provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(message, actions);

        Assert.Same(message, actions.DeadLetteredMessage);
        Assert.Null(actions.CompletedMessage);
        Assert.Empty(receiver.Orders);
    }

    internal static async Task VerifyOutboxAsync(SqlServerTestDatabase database)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var insert = connection.CreateCommand();
        insert.CommandText = $"""
            INSERT INTO {database.OutboxTableName}
                (Id, OutgoingMessageId, EndpointName, IncomingMessageId, OperationKind,
                 MessageType, Body, HeadersJson, CreatedUtc)
            VALUES (NEWID(), 'order-17', 'checkout', 'input-17', 'Send', @type, @body, @headers, SYSDATETIMEOFFSET())
            """;
        insert.Parameters.AddWithValue("@type", LegacyName);
        insert.Parameters.AddWithValue("@body", BinaryData.FromString(OrderV1).ToArray());
        insert.Parameters.AddWithValue("@headers", HeadersV1);
        await insert.ExecuteNonQueryAsync();

        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<SubmitOrder>("orders");
        var sender = new RecordingServiceBusSender();
        using var provider = Services()
            .AddSingleton(routes)
            .AddSingleton<IAzureServiceBusSender>(sender)
            .AddSingleton<AzureServiceBusMessageFactory>()
            .AddSingleton<IMiniBusOutboxDispatcher, AzureServiceBusTransportDispatcher>()
            .AddMiniBusSqlPersistence(database.ConnectionString, options => options.SchemaName = database.SchemaName)
            .BuildServiceProvider();

        var dispatcher = provider.GetRequiredService<SqlMiniBusOutboxDispatcher>();
        Assert.Equal(1, await dispatcher.DispatchPendingAsync());
        Assert.Equal(1, await database.CountDispatchedOutboxRowsAsync());
        var (destination, message) = Assert.Single(sender.Sends);
        Assert.Equal("orders", destination);
        Assert.Equal("order-17", message.MessageId);
        Assert.Equal(LegacyName, message.Subject);
        Assert.Equal(LegacyName, message.ApplicationProperties["MiniBus.MessageType"]);
        Assert.Equal(LegacyName, message.ApplicationProperties["MiniBus.EnclosedMessageTypes"]);
        Assert.Equal(BinaryData.FromString(OrderV1).ToArray(), message.Body.ToArray());

        var receiver = new Receiver();
        using var consumer = Consumer(receiver);
        await VerifyDeliveryAsync(consumer, ToReceivedMessage(message), receiver);
        Assert.Equal(0, await dispatcher.DispatchPendingAsync());
        Assert.Single(sender.Sends);
    }

    internal static async Task VerifySagaAsync(SqlServerTestDatabase database)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var insert = connection.CreateCommand();
        insert.CommandText = $"""
            INSERT INTO {database.SagaTableName} (Id, DataType, CorrelationId, Data, CreatedUtc, UpdatedUtc)
            VALUES (@id, @type, 'A17', @data, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET())
            """;
        var id = Guid.Parse("bc622e46-76c8-4083-a0ae-342cc5edf844");
        insert.Parameters.AddWithValue("@id", id);
        insert.Parameters.AddWithValue("@type", typeof(OrderState).AssemblyQualifiedName!);
        insert.Parameters.AddWithValue("@data", BinaryData.FromString(SagaV1).ToArray());
        await insert.ExecuteNonQueryAsync();

        using var provider = new ServiceCollection()
            .AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>()
            .AddMiniBusSqlPersistence(database.ConnectionString, options => options.SchemaName = database.SchemaName)
            .BuildServiceProvider();
        var persistence = provider.GetRequiredService<ISagaPersistence>();
        var loaded = await persistence.LoadAsync<OrderState>("A17");
        Assert.NotNull(loaded);
        Assert.Equal(id, loaded.Data.Id);
        Assert.Equal("A17", loaded.Data.CorrelationId);
        Assert.False(loaded.Data.IsCompleted);
        Assert.Equal(2, loaded.Data.Reserved);
        Assert.Null(loaded.Data.Warehouse);

        loaded.Data.Warehouse = "north";
        await persistence.SaveAsync(loaded.Data, loaded.Version);
        var saved = await persistence.LoadAsync<OrderState>("A17");
        Assert.NotNull(saved);
        Assert.NotEqual(loaded.Version, saved.Version);
        Assert.Equal(id, saved.Data.Id);
        Assert.Equal(2, saved.Data.Reserved);
        Assert.Equal("north", saved.Data.Warehouse);
    }

    private static ServiceBusReceivedMessage Queued(string json) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString(json), messageId: "queued-17", contentType: "application/json",
            properties: new Dictionary<string, object> { ["MiniBus.MessageType"] = LegacyName });

    private static IServiceCollection Services() => new ServiceCollection()
        .AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>()
        .AddMiniBusAzureFunctions(options => options.MessageIdentities.Map<SubmitOrder>("orders.submit", LegacyName));

    private static ServiceProvider Consumer(Receiver receiver) =>
        Services().AddSingleton<IHandleMessages<SubmitOrder>>(receiver).BuildServiceProvider();

    private static async Task VerifyDeliveryAsync(IServiceProvider provider, ServiceBusReceivedMessage message, Receiver receiver)
    {
        var actions = new RecordingMessageActions();
        await provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(message, actions);
        Assert.Same(message, actions.CompletedMessage);
        Assert.Null(actions.DeadLetteredMessage);
        Assert.Equal(new SubmitOrder("A17", 3, null), Assert.Single(receiver.Orders));
    }

    private sealed record SubmitOrder(string OrderId, int Quantity, string? Warehouse) : ICommand;

    private sealed class Receiver : IHandleMessages<SubmitOrder>
    {
        public List<SubmitOrder> Orders { get; } = [];

        public Task Handle(SubmitOrder message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Orders.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class OrderState : ISagaData
    {
        public Guid Id { get; set; }
        public string CorrelationId { get; set; } = "";
        public bool IsCompleted { get; set; }
        public int Reserved { get; set; }
        public string? Warehouse { get; set; }
    }
}
