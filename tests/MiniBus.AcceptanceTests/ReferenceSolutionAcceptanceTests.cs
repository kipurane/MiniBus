using System.Data.Common;
using Azure.Messaging.ServiceBus;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureFunctions.Settlement;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Recoverability;
using MiniBus.Core.Context;
using MiniBus.Core.Handlers;
using MiniBus.Core.Headers;
using MiniBus.Core.Persistence;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;
using MiniBus.Samples.Contracts.Billing;
using MiniBus.Samples.Contracts.Inventory;
using MiniBus.Samples.Billing.FunctionApp;
using MiniBus.Samples.Inventory.FunctionApp;
using MiniBus.Samples.Inventory.FunctionApp.Handlers;

namespace MiniBus.AcceptanceTests;

public sealed class ReferenceSolutionAcceptanceTests
{
    [Fact]
    public async Task InventoryReservations_DefaultAppendsAndShowcaseUsesSeparateStorage()
    {
        using var provider = BuildInventorySampleStyleProvider();
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var message = new ReserveInventory("invoice", "customer", "sku", 1);
        for (var i = 0; i < 2; i++)
        {
            var actions = new RecordingMessageActions();
            await processor.ProcessAsync(CreateReceivedMessage(message, "delivery", "flow"), actions);
            Assert.NotNull(actions.CompletedMessage);
        }
        Assert.Equal(2, provider.GetRequiredService<InventoryReservationLog>().Reservations.Count);

        var configuration = CreateInventoryConfiguration();
        configuration["ShowcaseSession"] = "minibus-check-test";
        configuration["ShowcaseSql"] = "Server=localhost,1433;Database=master";
        using var showcase = new ServiceCollection().AddInventoryMiniBus(configuration).BuildServiceProvider();
        Assert.NotNull(showcase.GetService<ShowcaseReservation>());
        Assert.Null(showcase.GetService<SqlInventoryReservations>());
        configuration["InventoryReservationsSql"] = "Server=unused";
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddInventoryMiniBus(configuration));
    }

    [Fact]
    public async Task SampleExporter_ObservesInventoryRetriesAndDeadLetterThroughBothHosts()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var inventory = new HostBuilder().ConfigureServices(services =>
            {
                var configuration = CreateInventoryConfiguration();
                configuration["MINIBUS_SAMPLE_PROCESSING_DIRECTORY"] = directory.FullName;
                Samples.Inventory.FunctionApp.Program.ConfigureServices(services, configuration);
                services.Replace(ServiceDescriptor.Transient<IHandleMessages<ReserveInventory>, FailingReservation>());
            }).Build();
            var id = Guid.NewGuid().ToString("N");
            var delivery = CreateReceivedMessage(new ReserveInventory("invoice", "customer", "sku", 1), id, "flow");
            var actions = new RecordingMessageActions();
            await inventory.Services.GetRequiredService<MiniBusProcessor>().ProcessAsync(delivery, actions);
            Assert.Same(delivery, actions.DeadLetteredMessage);

            // Start the publishers after processing so the initial tick includes the observation.
            await inventory.StartAsync();
            await WaitForFile("inventory.json");
            using var billing = new HostBuilder().ConfigureServices(services =>
            {
                var configuration = CreateBillingConfiguration();
                configuration["MINIBUS_SAMPLE_PROCESSING_DIRECTORY"] = directory.FullName;
                Samples.Billing.FunctionApp.Program.ConfigureServices(services, configuration);
                services.RemoveAll<IAzureServiceBusSender>();
                services.AddSingleton<IAzureServiceBusSender>(new RecordingServiceBusSender());
            }).Build();
            await billing.StartAsync();
            var path = await WaitForFile("processing.json");
            var snapshot = await Tooling.Core.MiniBusHealth.ReadProcessingAsync(path);
            Assert.Equal(new Tooling.Core.ProcessingEndpoint("Inventory", 1, id, 3, id),
                snapshot!.Endpoints.Single(row => row.EndpointName == "Inventory"));
            await billing.StopAsync();
            await inventory.StopAsync();
        }
        finally
        {
            directory.Delete(true);
        }

        async Task<string> WaitForFile(string name)
        {
            var path = Path.Combine(directory.FullName, name);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!File.Exists(path))
            {
                await Task.Delay(20, timeout.Token);
            }
            return path;
        }
    }

    private sealed class FailingReservation : IHandleMessages<ReserveInventory>
    {
        public Task Handle(ReserveInventory message, MiniBusContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Reservation unavailable");
    }

    [Fact]
    public async Task HandlerSql_RejectsCommandsOutsideProcessingAndWithPersistenceDisabled()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBillingMiniBus(CreateBillingConfiguration(billingSqlConnectionString: "Server=unused"));
        var attempts = new List<ISqlMiniBusCommandFactory>();
        services.AddScoped<IHandleMessages<InvoiceCreated>>(scope => new SqlBackedReferenceSolutionAcceptanceTests.InvoiceWriter(
            scope.GetRequiredService<ISqlMiniBusCommandFactory>(), "Unused", attempts));
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<ISqlMiniBusCommandFactory>();
        Assert.Throws<InvalidOperationException>(() => factory.CreateCommand());

        var options = provider.GetRequiredService<MiniBusProcessorOptions>();
        options.Persistence.EnableInbox = false;
        options.Persistence.EnableOutbox = false;
        options.EnableSagas = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<MiniBusProcessor>()
            .ProcessAsync(ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
                new InvoiceCreated("invoice", "customer", 42m), "event", "correlation")));
        Assert.Single(attempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SampleHosts_ValidateConfiguredTriggersAndConsumers(bool billing)
    {
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            if (billing)
            {
                Samples.Billing.FunctionApp.Program.ConfigureServices(services, CreateBillingConfiguration());
                services.RemoveAll<IAzureServiceBusSender>();
                services.AddSingleton<IAzureServiceBusSender>(new RecordingServiceBusSender());
            }
            else
            {
                Samples.Inventory.FunctionApp.Program.ConfigureServices(services, CreateInventoryConfiguration());
            }
        }).Build();

        await host.StartAsync();
        await host.StopAsync();
    }

    [Theory]
    [InlineData("seed")]
    [InlineData("--seed")]
    public void BillingSeedCommand_AcceptsDocumentedForms(string seedArgument)
    {
        Assert.True(BillingSampleSeeder.IsSeedCommand([seedArgument]));
    }

    [Fact]
    public async Task BillingTimeoutRetry_ReturnsToTimeoutQueue()
    {
        var sender = new RecordingServiceBusSender();
        await using var provider = BuildSampleStyleProvider(sender);
        var scheduler = provider.GetRequiredService<IAzureServiceBusDelayedRetryScheduler>();
        var message = CreateReceivedMessage(new InvoicePaymentTimeout("invoice"), "deadline", "workflow");
        await scheduler.ScheduleRetryAsync(message, typeof(InvoicePaymentTimeout), DateTimeOffset.UtcNow.AddSeconds(10),
            new Dictionary<string, string>());

        var retry = Assert.Single(sender.Schedules);
        Assert.Equal("billing-timeouts", retry.Destination);
        Assert.Equal("deadline", retry.Message.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
    }

    [Fact]
    public async Task Tier1_SampleStyleBillingWorkflow_ComposesWithoutInfrastructure()
    {
        var sender = new RecordingServiceBusSender();
        using var provider = BuildSampleStyleProvider(sender);
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var invoiceId = "invoice-1";
        var customerId = "customer-1";
        var commandActions = new RecordingMessageActions();

        await processor.ProcessAsync(
            CreateReceivedMessage(
                new CreateInvoice(invoiceId, customerId, 123.45m),
                messageId: "command-message-1",
                correlationId: "billing-correlation-1"),
            commandActions);

        Assert.NotNull(commandActions.CompletedMessage);
        Assert.Null(commandActions.DeadLetteredMessage);
        Assert.Contains(sender.Sends, send =>
            send.Destination == "billing-receipts"
            && HasMessageType<SendInvoiceReceipt>(send.Message));
        var reserveInventorySend = Assert.Single(sender.Sends, send =>
            send.Destination == BillingTopology.InventoryQueue
            && HasMessageType<ReserveInventory>(send.Message));
        var invoiceCreatedSend = Assert.Single(sender.Sends, send =>
            send.Destination == "domain-events"
            && HasMessageType<InvoiceCreated>(send.Message));

        using var inventoryProvider = BuildInventorySampleStyleProvider();
        var inventoryOptions = inventoryProvider.GetRequiredService<MiniBusProcessorOptions>();
        Assert.Empty(inventoryOptions.Recoverability.DelayedRetries);
        Assert.Null(inventoryProvider.GetService<IAzureServiceBusDelayedRetryScheduler>());
        var inventoryProcessor = inventoryProvider.GetRequiredService<MiniBusProcessor>();
        var inventoryActions = new RecordingMessageActions();
        await inventoryProcessor.ProcessAsync(ToReceivedMessage(reserveInventorySend.Message), inventoryActions);

        Assert.NotNull(inventoryActions.CompletedMessage);
        Assert.Null(inventoryActions.DeadLetteredMessage);
        var reservation = Assert.Single(
            inventoryProvider.GetRequiredService<InventoryReservationLog>().Reservations);
        Assert.Equal(invoiceId, reservation.InvoiceId);
        Assert.Equal(customerId, reservation.CustomerId);
        Assert.Equal("sample-sku", reservation.Sku);
        Assert.Equal(1, reservation.Quantity);

        var eventActions = new RecordingMessageActions();
        await processor.ProcessAsync(ToReceivedMessage(invoiceCreatedSend.Message), eventActions);

        Assert.NotNull(eventActions.CompletedMessage);
        Assert.Null(eventActions.DeadLetteredMessage);
        var timeoutSchedule = Assert.Single(sender.Schedules, schedule =>
            schedule.Destination == "billing-timeouts"
            && HasMessageType<InvoicePaymentTimeout>(schedule.Message));
        Assert.True(timeoutSchedule.ScheduledEnqueueTime > DateTimeOffset.UtcNow.AddDays(6));
        Assert.Equal(
            "command-message-1",
            invoiceCreatedSend.Message.ApplicationProperties[MiniBusHeaderNames.CausationId]);
        Assert.Equal(
            "billing-correlation-1",
            invoiceCreatedSend.Message.ApplicationProperties[MiniBusHeaderNames.CorrelationId]);
    }

    private static ServiceProvider BuildSampleStyleProvider(RecordingServiceBusSender sender)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBillingMiniBus(CreateBillingConfiguration());
        services.RemoveAll<IAzureServiceBusSender>();
        services.AddSingleton<IAzureServiceBusSender>(sender);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static ServiceProvider BuildInventorySampleStyleProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInventoryMiniBus(CreateInventoryConfiguration());

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    internal static ServiceBusReceivedMessage CreateReceivedMessage<TMessage>(
        TMessage message,
        string messageId,
        string correlationId)
    {
        var serializer = new SystemTextJsonMessageSerializer();
        var messageType = typeof(TMessage);
        var properties = new Dictionary<string, object>
        {
            [MiniBusHeaderNames.MessageType] = messageType.AssemblyQualifiedName!,
            [MiniBusHeaderNames.EnclosedMessageTypes] = messageType.AssemblyQualifiedName!,
            [MiniBusHeaderNames.MessageId] = messageId,
            [MiniBusHeaderNames.CorrelationId] = correlationId,
            [MiniBusHeaderNames.ContentType] = "application/json"
        };

        return ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: serializer.Serialize(message!, messageType),
            messageId: messageId,
            correlationId: correlationId,
            contentType: "application/json",
            subject: messageType.AssemblyQualifiedName,
            properties: properties);
    }

    internal static ServiceBusReceivedMessage ToReceivedMessage(ServiceBusMessage message)
    {
        return ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: message.Body,
            messageId: message.MessageId,
            correlationId: message.CorrelationId,
            contentType: message.ContentType,
            subject: message.Subject,
            properties: message.ApplicationProperties.ToDictionary(
                pair => pair.Key,
                pair => pair.Value));
    }

    internal static bool HasMessageType<TMessage>(ServiceBusMessage message)
    {
        return message.ApplicationProperties.TryGetValue(MiniBusHeaderNames.MessageType, out var value)
               && value is string typeName
               && CreateSampleIdentities().Resolve(typeName) == typeof(TMessage);
    }

    private static MiniBus.Core.Identity.MiniBusMessageIdentityRegistry CreateSampleIdentities()
    {
        var identities = new MiniBus.Core.Identity.MiniBusMessageIdentityRegistry();
        MiniBus.Samples.Contracts.SampleMessageIdentities.Configure(identities);
        return identities;
    }

    internal static IConfiguration CreateBillingConfiguration(
        string? serviceBusConnectionString = null,
        string? billingSqlConnectionString = null,
        string? billingSqlSchemaName = null)
    {
        var settings = new Dictionary<string, string?>
        {
            [BillingTopology.ServiceBusConnectionSetting] =
                serviceBusConnectionString ?? BillingTopology.EmulatorConnectionString,
            [BillingSampleSqlPersistence.EnabledSetting] =
                (!string.IsNullOrWhiteSpace(billingSqlConnectionString)).ToString()
        };

        if (!string.IsNullOrWhiteSpace(billingSqlConnectionString))
        {
            settings[BillingSampleSqlPersistence.ConnectionSetting] = billingSqlConnectionString;

            if (!string.IsNullOrWhiteSpace(billingSqlSchemaName))
            {
                settings[BillingSampleSqlPersistence.SchemaSetting] = billingSqlSchemaName;
            }
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
    }

    internal static IConfiguration CreateInventoryConfiguration(
        string? serviceBusConnectionString = null)
    {
        var settings = new Dictionary<string, string?>
        {
            [InventoryTopology.ServiceBusConnectionSetting] =
                serviceBusConnectionString ?? InventoryTopology.EmulatorConnectionString
        };

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
    }

    internal sealed class RecordingServiceBusSender : IAzureServiceBusSender
    {
        public List<(string Destination, ServiceBusMessage Message)> Sends { get; } = new();

        public List<(string Destination, ServiceBusMessage Message, DateTimeOffset ScheduledEnqueueTime)> Schedules { get; } = new();

        public Task SendAsync(
            string destination,
            ServiceBusMessage message,
            CancellationToken cancellationToken = default)
        {
            Sends.Add((destination, message));
            return Task.CompletedTask;
        }

        public Task<long> ScheduleAsync(
            string destination,
            ServiceBusMessage message,
            DateTimeOffset scheduledEnqueueTime,
            CancellationToken cancellationToken = default)
        {
            Schedules.Add((destination, message, scheduledEnqueueTime));
            return Task.FromResult(1L);
        }
    }

    internal sealed class RecordingMessageActions : IMiniBusMessageActions
    {
        public ServiceBusReceivedMessage? CompletedMessage { get; private set; }

        public ServiceBusReceivedMessage? DeadLetteredMessage { get; private set; }

        public Task CompleteMessageAsync(
            ServiceBusReceivedMessage message,
            CancellationToken cancellationToken = default)
        {
            CompletedMessage = message;
            return Task.CompletedTask;
        }

        public Task DeadLetterMessageAsync(
            ServiceBusReceivedMessage message,
            string deadLetterReason,
            string? deadLetterErrorDescription = null,
            CancellationToken cancellationToken = default)
        {
            DeadLetteredMessage = message;
            return Task.CompletedTask;
        }
    }
}

public sealed class SqlBackedReferenceSolutionAcceptanceTests :
    IClassFixture<SqlBackedReferenceSolutionAcceptanceTests.SqlServerFixture>
{
    private const string ConnectionStringEnvironmentVariable = "MINIBUS_SQLSERVER_TEST_CONNECTION_STRING";
    private const string SqlServerImage = "mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04";
    private readonly SqlServerFixture _fixture;

    public SqlBackedReferenceSolutionAcceptanceTests(SqlServerFixture fixture)
    {
        _fixture = fixture;
    }

    [SqlServerFact]
    public async Task InventoryReservations_RaceRestartAndConflictPreserveCommittedDetails()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var schema = $"[{database.SchemaName}]";
        var script = await File.ReadAllTextAsync(Path.GetFullPath(
            "../../../../../samples/MiniBus.Samples.Inventory.FunctionApp/InventoryReservations.sql",
            AppContext.BaseDirectory));
        await database.ExecuteNonQueryAsync(script.Replace("[dbo]", schema, StringComparison.Ordinal));
        var table = $"{schema}.[InventoryReservations]";
        var original = new ReserveInventory("invoice", "buyer", "sku", 2);

        ServiceProvider Worker()
        {
            var configuration = ReferenceSolutionAcceptanceTests.CreateInventoryConfiguration();
            configuration["InventoryReservationsSql"] = database.ConnectionString;
            configuration["InventoryReservationsSchema"] = database.SchemaName;
            var services = new ServiceCollection();
            services.AddLogging();
            Samples.Inventory.FunctionApp.Program.ConfigureServices(services, configuration);
            return services.BuildServiceProvider();
        }

        static async Task Deliver(ServiceProvider worker, ReserveInventory command, string id, bool conflict = false)
        {
            var actions = new ReferenceSolutionAcceptanceTests.RecordingMessageActions();
            var message = ReferenceSolutionAcceptanceTests.CreateReceivedMessage(command, id, "flow");
            await worker.GetRequiredService<MiniBusProcessor>().ProcessAsync(message, actions);
            Assert.Same(message, conflict ? actions.DeadLetteredMessage : actions.CompletedMessage);
            Assert.Null(conflict ? actions.CompletedMessage : actions.DeadLetteredMessage);
            Assert.Empty(worker.GetRequiredService<InventoryReservationLog>().Reservations);
        }

        using (var first = Worker())
        using (var second = Worker())
        {
            await Task.WhenAll(Deliver(first, original, "a"), Deliver(second, original, "b"));
            Assert.Equal(1, await database.CountRowsAsync(table));
            var interrupted = ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
                original with { InvoiceId = "Invoice" }, "lost", "flow");
            await Assert.ThrowsAsync<IOException>(() => first.GetRequiredService<MiniBusProcessor>()
                .ProcessAsync(interrupted, new InterruptedCompletion()));
            Assert.Equal(2, await database.CountRowsAsync(table));
        }

        using var restarted = Worker();
        await Deliver(restarted, original with { InvoiceId = "Invoice" }, "lost");
        Assert.Equal(2, await database.CountRowsAsync(table));
        await Deliver(restarted, original with { InvoiceId = "invoice " }, "space");
        Assert.Equal(3, await database.CountRowsAsync(table));
        var nulSuffix = original with { InvoiceId = "invoice\0" };
        await Deliver(restarted, nulSuffix, "nul");
        Assert.Equal(4, await database.CountRowsAsync(table));
        await Deliver(restarted, nulSuffix, "nul-replay");
        Assert.Equal(4, await database.CountRowsAsync(table));
        foreach (var conflict in new[]
        {
            original with { CustomerId = "Buyer" },
            original with { Sku = "sku " },
            original with { Quantity = 3 }
        })
        {
            await Deliver(restarted, conflict, "a", conflict: true);
            var rows = await database.QueryStringsAsync(
                $"SELECT CONCAT(InvoiceId, '|', CustomerId, '|', Sku, '|', Quantity) FROM {table}");
            Assert.Equal(new[] { "Invoice|buyer|sku|2", "invoice\0|buyer|sku|2", "invoice |buyer|sku|2", "invoice|buyer|sku|2" },
                rows.Order(StringComparer.Ordinal));
        }
    }

    private sealed class InterruptedCompletion : IMiniBusMessageActions
    {
        public Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
            => throw new IOException("Completion interrupted.");

        public Task DeadLetterMessageAsync(ServiceBusReceivedMessage message, string deadLetterReason,
            string? deadLetterErrorDescription = null, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Unexpected dead letter.");
    }

    [SqlServerFact]
    public async Task Tier2_ContractCompatibility_ReplaysLegacyOutboxRow()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await ContractCompatibilityTests.VerifyOutboxAsync(database);
    }

    [SqlServerFact]
    public async Task Tier2_ContractCompatibility_ResumesLegacySaga()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await ContractCompatibilityTests.VerifySagaAsync(database);
    }

    [SqlServerFact]
    public async Task Tier2_OutboxSnapshotsMutablePayloads()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await OutgoingMessageMetadataTests.VerifySnapshotsAsync(database);
    }

    [SqlServerFact]
    public async Task Tier2_OutgoingMessageMetadata_ClaimCheckedRetryPreservesSiblingIdentityOnSqlReplay()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await OutgoingMessageMetadataTests.VerifySqlReplayAsync(database);
    }

    [SqlServerFact]
    public async Task Tier2_DelayedRetry_CommitsOnceUnderTheOriginalInboxKey()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var sender = new ReferenceSolutionAcceptanceTests.RecordingServiceBusSender();
        var handler = new FailTwiceHandler();
        using var provider = BuildSqlBackedProvider(database, sender,
            services => services.AddSingleton<IHandleMessages<InvoiceCreated>>(handler));
        provider.GetRequiredService<MiniBusProcessorOptions>().Recoverability.ImmediateRetries = 0;
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var envelope = ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
            new InvoiceCreated("invoice-retry", "customer", 42m), "invoice-event", "correlation");
        var original = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: envelope.Body,
            messageId: "broker-id",
            properties: new Dictionary<string, object>(envelope.ApplicationProperties));
        var delivery = original;
        var actions = new ReferenceSolutionAcceptanceTests.RecordingMessageActions();

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            await processor.ProcessAsync(delivery, actions);
            Assert.Same(delivery, actions.CompletedMessage);
            Assert.Equal(0, await database.CountRowsAsync(database.InboxTableName));
            Assert.Equal(attempt, sender.Schedules.Count);
            var (destination, retry, _) = sender.Schedules.Last();
            Assert.Equal(BillingTopology.InputQueue, destination);
            Assert.NotEqual(delivery.MessageId, retry.MessageId);
            Assert.Equal("invoice-event", retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
            Assert.Equal(attempt.ToString(), retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.DelayedAttempt]);
            delivery = ReferenceSolutionAcceptanceTests.ToReceivedMessage(retry);
        }

        await processor.ProcessAsync(delivery, actions);
        Assert.Same(delivery, actions.CompletedMessage);
        await processor.ProcessAsync(original, actions);
        Assert.Same(original, actions.CompletedMessage);
        Assert.Equal(3, handler.Attempts);
        Assert.Equal("invoice-event", Assert.Single(await database.QueryStringsAsync(
            $"SELECT MessageId FROM {database.InboxTableName} WHERE EndpointName = 'Billing'")));
    }

    private sealed class FailTwiceHandler : IHandleMessages<InvoiceCreated>
    {
        public int Attempts { get; private set; }

        public Task Handle(InvoiceCreated message, MiniBusContext context, CancellationToken cancellationToken)
        {
            if (++Attempts <= 2)
            {
                throw new InvalidOperationException("Temporary failure");
            }

            return Task.CompletedTask;
        }
    }

    [SqlServerFact]
    public async Task Tier2_SqlBackedBillingWorkflow_RecordsDurableProcessingEffects()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var sender = new ReferenceSolutionAcceptanceTests.RecordingServiceBusSender();
        using var provider = BuildSqlBackedProvider(database, sender);
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var invoiceId = "invoice-sql-1";
        var customerId = "customer-sql-1";
        var commandActions = new ReferenceSolutionAcceptanceTests.RecordingMessageActions();

        await processor.ProcessAsync(
            ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
                new CreateInvoice(invoiceId, customerId, 123.45m),
                messageId: "command-message-sql-1",
                correlationId: "billing-correlation-sql-1"),
            commandActions);

        Assert.NotNull(commandActions.CompletedMessage);
        Assert.Null(commandActions.DeadLetteredMessage);
        Assert.Empty(sender.Sends);
        Assert.Empty(sender.Schedules);

        var eventActions = new ReferenceSolutionAcceptanceTests.RecordingMessageActions();
        await processor.ProcessAsync(
            ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
                new InvoiceCreated(invoiceId, customerId, 123.45m),
                messageId: "event-message-sql-1",
                correlationId: "billing-correlation-sql-1"),
            eventActions);

        Assert.NotNull(eventActions.CompletedMessage);
        Assert.Null(eventActions.DeadLetteredMessage);
        Assert.Equal(2, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(4, await database.CountRowsAsync(database.OutboxTableName));
        Assert.Equal(1, await database.CountRowsAsync(database.SagaTableName));

        var operationKinds = await database.QueryStringsAsync($"""
            SELECT OperationKind
            FROM {database.OutboxTableName}
            ORDER BY OperationKind;
            """);
        Assert.Contains("Publish", operationKinds);
        Assert.Contains("Schedule", operationKinds);
        Assert.Contains("Send", operationKinds);

        var scheduledMessageType = await database.QueryScalarAsync<string>($"""
            SELECT MessageType
            FROM {database.OutboxTableName}
            WHERE OperationKind = 'Schedule';
            """);
        Assert.Equal("billing.invoice-payment-timeout", scheduledMessageType);

        var sagaCorrelationId = await database.QueryScalarAsync<string>($"""
            SELECT CorrelationId
            FROM {database.SagaTableName};
            """);
        Assert.Equal(invoiceId, sagaCorrelationId);
    }

    [SqlServerFact]
    public async Task Tier2_SqlBackedBillingWorkflow_DrainsOutboxThroughConfiguredTransport()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var sender = new ReferenceSolutionAcceptanceTests.RecordingServiceBusSender();
        using var provider = BuildSqlBackedProvider(database, sender);
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var invoiceId = "invoice-sql-drain-1";
        var customerId = "customer-sql-drain-1";
        var commandActions = new ReferenceSolutionAcceptanceTests.RecordingMessageActions();

        await processor.ProcessAsync(
            ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
                new CreateInvoice(invoiceId, customerId, 123.45m),
                messageId: "command-message-sql-drain-1",
                correlationId: "billing-correlation-sql-drain-1"),
            commandActions);

        var eventActions = new ReferenceSolutionAcceptanceTests.RecordingMessageActions();
        await processor.ProcessAsync(
            ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
                new InvoiceCreated(invoiceId, customerId, 123.45m),
                messageId: "event-message-sql-drain-1",
                correlationId: "billing-correlation-sql-drain-1"),
            eventActions);

        Assert.NotNull(commandActions.CompletedMessage);
        Assert.Null(commandActions.DeadLetteredMessage);
        Assert.NotNull(eventActions.CompletedMessage);
        Assert.Null(eventActions.DeadLetteredMessage);
        Assert.Empty(sender.Sends);
        Assert.Empty(sender.Schedules);
        Assert.Equal(4, await database.CountRowsAsync(database.OutboxTableName));
        Assert.Equal(4, await database.CountPendingOutboxRowsAsync());
        Assert.Equal(0, await database.CountDispatchedOutboxRowsAsync());

        var dispatcher = provider.GetRequiredService<SqlMiniBusOutboxDispatcher>();
        var dispatched = await dispatcher.DispatchPendingAsync();

        Assert.Equal(4, dispatched);
        Assert.Contains(sender.Sends, send =>
            send.Destination == "billing-receipts"
            && ReferenceSolutionAcceptanceTests.HasMessageType<SendInvoiceReceipt>(send.Message));
        Assert.Contains(sender.Sends, send =>
            send.Destination == BillingTopology.InventoryQueue
            && ReferenceSolutionAcceptanceTests.HasMessageType<ReserveInventory>(send.Message));
        Assert.Contains(sender.Sends, send =>
            send.Destination == "domain-events"
            && ReferenceSolutionAcceptanceTests.HasMessageType<InvoiceCreated>(send.Message));
        var timeoutSchedule = Assert.Single(sender.Schedules, schedule =>
            schedule.Destination == "billing-timeouts"
            && ReferenceSolutionAcceptanceTests.HasMessageType<InvoicePaymentTimeout>(schedule.Message));
        Assert.True(timeoutSchedule.ScheduledEnqueueTime > DateTimeOffset.UtcNow.AddDays(6));
        Assert.Equal(4, await database.CountDispatchedOutboxRowsAsync());
        Assert.Equal(0, await database.CountPendingOutboxRowsAsync());
    }

    [SqlServerFact]
    public async Task Tier2_ExactKeys_RunsHandlerOncePerDistinctMessageId()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var counter = new CountingHandler();
        using var provider = BuildSqlBackedProvider(database, new ReferenceSolutionAcceptanceTests.RecordingServiceBusSender(),
            services => services.AddSingleton<IHandleMessages<CreateInvoice>>(counter));
        provider.GetRequiredService<MiniBusProcessorOptions>().EnableSagas = false;
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var expected = 0;
        foreach (var id in new[] { "Cafe", "cafe", "Café", "Cafe " })
        {
            expected++;
            for (var i = 0; i < 2; i++)
            {
                await ProcessAsync(processor, new CreateInvoice("invoice", "customer", 42m), id, "flow");
                Assert.Equal(expected, counter.Calls);
                Assert.Equal(expected, await database.CountRowsAsync(database.InboxTableName));
            }
        }
    }

    [SqlServerFact]
    public async Task Tier2_SqlBackedBillingWorkflow_SkipsDuplicateInboxMessages()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var sender = new ReferenceSolutionAcceptanceTests.RecordingServiceBusSender();
        using var provider = BuildSqlBackedProvider(database, sender);
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var invoiceId = "invoice-sql-duplicate-1";
        var customerId = "customer-sql-duplicate-1";

        await ProcessAsync(
            processor,
            new CreateInvoice(invoiceId, customerId, 123.45m),
            messageId: "command-message-sql-duplicate-1",
            correlationId: "billing-correlation-sql-duplicate-1");
        await ProcessAsync(
            processor,
            new CreateInvoice(invoiceId, customerId, 123.45m),
            messageId: "command-message-sql-duplicate-1",
            correlationId: "billing-correlation-sql-duplicate-1");
        await ProcessAsync(
            processor,
            new InvoiceCreated(invoiceId, customerId, 123.45m),
            messageId: "event-message-sql-duplicate-1",
            correlationId: "billing-correlation-sql-duplicate-1");
        await ProcessAsync(
            processor,
            new InvoiceCreated(invoiceId, customerId, 123.45m),
            messageId: "event-message-sql-duplicate-1",
            correlationId: "billing-correlation-sql-duplicate-1");

        Assert.Equal(2, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(4, await database.CountRowsAsync(database.OutboxTableName));
        Assert.Equal(1, await database.CountRowsAsync(database.SagaTableName));
        Assert.Empty(sender.Sends);
        Assert.Empty(sender.Schedules);
    }

    [SqlServerFact]
    public async Task Tier2_HandlerSql_RollsBackWithSagaAndOutboxThenCommitsOnce()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var attempts = new List<ISqlMiniBusCommandFactory>();
        using var provider = BuildBusinessProvider(database, attempts);
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var delivery = ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
            new InvoiceCreated("invoice", "customer", 42m), "event", "correlation");

        await database.ExecuteNonQueryAsync($"""
            CREATE TABLE [{database.SchemaName}].Invoices (Id nvarchar(100) PRIMARY KEY);
            ALTER TABLE {database.OutboxTableName} ADD CONSTRAINT RejectSchedule CHECK (OperationKind <> 'Schedule');
            """);

        var failure = await Assert.ThrowsAsync<MiniBusPersistenceCommitException>(() => processor.ProcessAsync(delivery));
        Assert.Contains("RejectSchedule", Assert.IsType<SqlException>(failure.InnerException).Message);
        var failedAttempt = Assert.Single(attempts);
        Assert.Throws<InvalidOperationException>(() => failedAttempt.CreateCommand());
        await AssertBusinessEffectsAsync(database, 0);

        await database.ExecuteNonQueryAsync($"ALTER TABLE {database.OutboxTableName} DROP CONSTRAINT RejectSchedule;");
        await processor.ProcessAsync(delivery);
        await processor.ProcessAsync(delivery);
        Assert.Equal(2, attempts.Count);
        Assert.NotSame(attempts[0], attempts[1]);
        Assert.Throws<InvalidOperationException>(() => attempts[1].CreateCommand());
        await AssertBusinessEffectsAsync(database, 1);
    }

    [SqlServerFact]
    public async Task Tier2_HandlerSql_ImmediateRetriesUseFreshTransactions()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.ExecuteNonQueryAsync($"CREATE TABLE [{database.SchemaName}].Invoices (Id nvarchar(100) PRIMARY KEY);");
        var attempts = new List<ISqlMiniBusCommandFactory>();
        var failure = new FailTwiceHandler();
        using var provider = BuildSqlBackedProvider(database, new ReferenceSolutionAcceptanceTests.RecordingServiceBusSender(), services =>
        {
            services.AddScoped<IHandleMessages<InvoiceCreated>>(scope => new InvoiceWriter(
                scope.GetRequiredService<ISqlMiniBusCommandFactory>(), database.SchemaName, attempts));
            services.AddSingleton<IHandleMessages<InvoiceCreated>>(failure);
        });
        provider.GetRequiredService<MiniBusProcessorOptions>().Recoverability.ImmediateRetries = 2;

        await ProcessAsync(provider.GetRequiredService<MiniBusProcessor>(),
            new InvoiceCreated("invoice", "customer", 42m), "event", "correlation");

        Assert.Equal(3, failure.Attempts);
        Assert.Equal(3, attempts.Distinct().Count());
        Assert.All(attempts, factory => Assert.Throws<InvalidOperationException>(() => factory.CreateCommand()));
        await AssertBusinessEffectsAsync(database, 1);
    }

    [SqlServerFact]
    public async Task Tier2_HandlerSql_LeavesTransactionCompletionToCaller()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.ExecuteNonQueryAsync($"CREATE TABLE [{database.SchemaName}].Invoices (Id nvarchar(100) PRIMARY KEY);");
        var sessions = new TransactionSessionFactory(database);
        var attempts = new List<ISqlMiniBusCommandFactory>();
        using var provider = BuildBusinessProvider(database, attempts, sessions);
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        foreach (var commit in new[] { false, true })
        {
            await using var transaction = await connection.BeginTransactionAsync();
            sessions.Transaction = transaction;
            await processor.ProcessAsync(ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
                new InvoiceCreated("invoice", "customer", 42m), "event", "correlation"));
            Assert.Throws<InvalidOperationException>(() => attempts.Last().CreateCommand());
            if (commit)
            {
                await transaction.CommitAsync();
            }
            else
            {
                await transaction.RollbackAsync();
            }

            await AssertBusinessEffectsAsync(database, commit ? 1 : 0);
        }
    }

    private static ServiceProvider BuildBusinessProvider(
        SqlServerTestDatabase database,
        List<ISqlMiniBusCommandFactory> attempts,
        TransactionSessionFactory? sessions = null)
    {
        return BuildSqlBackedProvider(database, new ReferenceSolutionAcceptanceTests.RecordingServiceBusSender(), services =>
        {
            services.AddScoped<IHandleMessages<InvoiceCreated>>(scope => new InvoiceWriter(
                scope.GetRequiredService<ISqlMiniBusCommandFactory>(), database.SchemaName, attempts));
            if (sessions is not null)
            {
                services.AddSingleton<IMiniBusPersistenceSessionFactory>(sessions);
            }
        });
    }

    private static async Task AssertBusinessEffectsAsync(SqlServerTestDatabase database, int expected)
    {
        Assert.Equal(expected, await database.CountRowsAsync($"[{database.SchemaName}].Invoices"));
        Assert.Equal(expected, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(expected, await database.CountRowsAsync(database.SagaTableName));
        Assert.Equal(expected, await database.CountRowsAsync(database.OutboxTableName));
    }

    internal sealed class InvoiceWriter(
        ISqlMiniBusCommandFactory factory,
        string schemaName,
        List<ISqlMiniBusCommandFactory> attempts) : IHandleMessages<InvoiceCreated>
    {
        public async Task Handle(InvoiceCreated message, MiniBusContext context, CancellationToken cancellationToken)
        {
            attempts.Add(factory);
            await using var command = factory.CreateCommand();
            command.CommandText = $"INSERT INTO [{schemaName}].Invoices (Id) VALUES (@Id);";
            command.Parameters.Add(new SqlParameter("@Id", message.InvoiceId));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    [SqlServerFact]
    public async Task Tier2_PersistenceModes_MiniBusOwnedTransaction()
    {
        await VerifyPersistenceModeAsync(inbox: false, outbox: false, callerOwned: false);
        await VerifyPersistenceModeAsync(inbox: false, outbox: true, callerOwned: false);
        await VerifyPersistenceModeAsync(inbox: true, outbox: false, callerOwned: false);
        await VerifyPersistenceModeAsync(inbox: true, outbox: true, callerOwned: false);
    }

    [SqlServerFact]
    public async Task Tier2_PersistenceModes_CallerOwnedTransaction()
    {
        await VerifyPersistenceModeAsync(inbox: false, outbox: false, callerOwned: true);
        await VerifyPersistenceModeAsync(inbox: false, outbox: true, callerOwned: true);
        await VerifyPersistenceModeAsync(inbox: true, outbox: false, callerOwned: true);
        await VerifyPersistenceModeAsync(inbox: true, outbox: true, callerOwned: true);
    }

    private async Task VerifyPersistenceModeAsync(bool inbox, bool outbox, bool callerOwned)
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var sender = new ReferenceSolutionAcceptanceTests.RecordingServiceBusSender();
        var counter = new CountingHandler();
        var invoice = new CreateInvoice("invoice", "customer", 42m);

        var sessions = new TransactionSessionFactory(database);
        using var provider = BuildSqlBackedProvider(database, sender, services =>
        {
            services.AddSingleton<IHandleMessages<CreateInvoice>>(counter);
            if (callerOwned)
            {
                services.AddSingleton<IMiniBusPersistenceSessionFactory>(sessions);
            }
        });
        var options = provider.GetRequiredService<MiniBusProcessorOptions>();
        options.EnableSagas = false;
        options.Persistence.EnableInbox = inbox;
        options.Persistence.EnableOutbox = outbox;

        async Task AssertEffectsAsync(int calls, int inboxRows, int outboxRows)
        {
            Assert.Equal(calls, counter.Calls);
            // CreateInvoice publishes one event and sends two commands.
            Assert.Equal(outbox ? 0 : calls * 3, sender.Sends.Count);
            Assert.Equal(inboxRows, await database.CountRowsAsync(database.InboxTableName));
            Assert.Equal(outboxRows, await database.CountRowsAsync(database.OutboxTableName));
        }

        if (!inbox && outbox)
        {
            Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<MiniBusProcessor>());
            await AssertEffectsAsync(0, 0, 0);
            return;
        }

        var processor = provider.GetRequiredService<MiniBusProcessor>();
        async Task DeliverAsync(bool rollback = false)
        {
            if (!callerOwned)
            {
                await ProcessAsync(processor, invoice, "id", "correlation");
                return;
            }

            await using var connection = database.CreateConnection();
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            sessions.Transaction = transaction;
            await processor.ProcessAsync(
                ReferenceSolutionAcceptanceTests.CreateReceivedMessage(invoice, "id", "correlation"));
            if (rollback)
            {
                await transaction.RollbackAsync();
            }
            else
            {
                await transaction.CommitAsync();
            }
        }

        if (callerOwned)
        {
            await DeliverAsync(rollback: true);
            await AssertEffectsAsync(1, 0, 0);
        }

        var calls = callerOwned ? 2 : 1;
        await DeliverAsync();
        await AssertEffectsAsync(calls, inbox ? 1 : 0, outbox ? 3 : 0);
        await DeliverAsync();
        await AssertEffectsAsync(inbox ? calls : calls + 1, inbox ? 1 : 0, outbox ? 3 : 0);
        Assert.Equal(callerOwned && inbox ? 3 : 0, sessions.Created);
    }

    private sealed class CountingHandler : IHandleMessages<CreateInvoice>
    {
        public int Calls { get; private set; }

        public Task Handle(CreateInvoice message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class TransactionSessionFactory(SqlServerTestDatabase database) : IMiniBusPersistenceSessionFactory
    {
        private readonly SqlMiniBusPersistenceSessionFactory _factory = new(
            new MiniBusSqlPersistenceOptions { SchemaName = database.SchemaName },
            new SystemTextJsonMessageSerializer());

        public DbTransaction? Transaction { get; set; }
        public int Created { get; private set; }

        public ValueTask<IMiniBusPersistenceSession> CreateAsync(CancellationToken cancellationToken = default)
        {
            var transaction = Transaction ?? throw new InvalidOperationException("Missing caller transaction.");
            Created++;
            return ValueTask.FromResult(_factory.CreateForTransaction(transaction.Connection!, transaction));
        }
    }

    private static ServiceProvider BuildSqlBackedProvider(
        SqlServerTestDatabase database,
        ReferenceSolutionAcceptanceTests.RecordingServiceBusSender sender,
        Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBillingMiniBus(ReferenceSolutionAcceptanceTests.CreateBillingConfiguration(
            billingSqlConnectionString: database.ConnectionString,
            billingSqlSchemaName: database.SchemaName));
        configure?.Invoke(services);
        services.RemoveAll<IAzureServiceBusSender>();
        services.AddSingleton<IAzureServiceBusSender>(sender);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }

    private static async Task ProcessAsync<TMessage>(
        MiniBusProcessor processor,
        TMessage message,
        string messageId,
        string correlationId)
    {
        var actions = new ReferenceSolutionAcceptanceTests.RecordingMessageActions();

        await processor.ProcessAsync(
            ReferenceSolutionAcceptanceTests.CreateReceivedMessage(
                message,
                messageId,
                correlationId),
            actions);

        Assert.NotNull(actions.CompletedMessage);
        Assert.Null(actions.DeadLetteredMessage);
    }

    public sealed class SqlServerFixture : IAsyncLifetime
    {
        private readonly string? _externalConnectionString;
        private Testcontainers.MsSql.MsSqlContainer? _container;
        private Exception? _startupException;

        public SqlServerFixture()
        {
            _externalConnectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);
        }

        public async Task InitializeAsync()
        {
            if (!string.IsNullOrWhiteSpace(_externalConnectionString))
            {
                return;
            }

            try
            {
                _container = new Testcontainers.MsSql.MsSqlBuilder()
                    .WithImage(SqlServerImage)
                    .WithCreateParameterModifier(parameters =>
                    {
                        parameters.Platform = "linux/amd64";
                    })
                    .Build();

                await _container.StartAsync();
            }
            catch (Exception exception)
            {
                _startupException = exception;
            }
        }

        public async Task DisposeAsync()
        {
            if (_container is not null)
            {
                await _container.DisposeAsync();
            }
        }

        internal async Task<SqlServerTestDatabase> CreateDatabaseAsync()
        {
            if (_startupException is not null)
            {
                throw new InvalidOperationException(
                    $"SQL Server Testcontainers startup failed for {SqlServerImage} on linux/amd64. " +
                    "On Apple Silicon, ensure Docker Desktop can run amd64 Linux containers. " +
                    $"Alternatively set {ConnectionStringEnvironmentVariable}. " +
                    $"Original error: {_startupException.Message}");
            }

            var connectionString = !string.IsNullOrWhiteSpace(_externalConnectionString)
                ? _externalConnectionString
                : _container?.GetConnectionString();

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    $"Set {ConnectionStringEnvironmentVariable} or enable Docker to run SQL Server-backed MiniBus acceptance tests.");
            }

            var database = new SqlServerTestDatabase(
                connectionString,
                $"MiniBusAcceptance_{Guid.NewGuid():N}");
            await database.ApplySchemaAsync();
            return database;
        }
    }

    internal sealed class SqlServerTestDatabase : IAsyncDisposable
    {
        public SqlServerTestDatabase(string connectionString, string schemaName)
        {
            ConnectionString = connectionString;
            SchemaName = schemaName;
            InboxTableName = $"[{SchemaName}].[Inbox]";
            OutboxTableName = $"[{SchemaName}].[Outbox]";
            SagaTableName = $"[{SchemaName}].[Sagas]";
        }

        public string ConnectionString { get; }

        public string SchemaName { get; }

        public string InboxTableName { get; }

        public string OutboxTableName { get; }

        public string SagaTableName { get; }

        public SqlConnection CreateConnection()
        {
            return new SqlConnection(ConnectionString);
        }

        public async Task<int> CountRowsAsync(string tableName)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }

        public Task<int> CountPendingOutboxRowsAsync()
        {
            return CountRowsWhereAsync(OutboxTableName, "DispatchedUtc IS NULL");
        }

        public Task<int> CountDispatchedOutboxRowsAsync()
        {
            return CountRowsWhereAsync(OutboxTableName, "DispatchedUtc IS NOT NULL");
        }

        public async Task<IReadOnlyList<string>> QueryStringsAsync(string commandText)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = commandText;

            var values = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                values.Add(reader.GetString(0));
            }

            return values;
        }

        public async Task<T?> QueryScalarAsync<T>(string commandText)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = commandText;

            var value = await command.ExecuteScalarAsync();
            if (value is null or DBNull)
            {
                return default;
            }

            return (T)value;
        }

        private async Task<int> CountRowsWhereAsync(string tableName, string whereClause)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {tableName} WHERE {whereClause};";
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }

        public async Task ApplySchemaAsync()
        {
            var schemaDirectory = Path.GetFullPath(
                "../../../../../src/MiniBus.Persistence.Sql/Schema",
                AppContext.BaseDirectory);
            var scriptPaths = Directory.GetFiles(schemaDirectory, "*.sql");
            var invalidScript = scriptPaths
                .Select(Path.GetFileName)
                .FirstOrDefault(name => !IsVersionedSchemaScriptName(name));

            if (invalidScript is not null)
            {
                throw new InvalidOperationException(
                    $"MiniBus SQL schema scripts must use a three-digit migration prefix such as '001-'. Invalid script: {invalidScript}");
            }

            foreach (var scriptPath in scriptPaths.Order(StringComparer.Ordinal))
            {
                var script = File.ReadAllText(scriptPath);
                script = script
                    .Replace("SCHEMA_ID(N'MiniBus')", $"SCHEMA_ID(N'{SchemaName}')", StringComparison.Ordinal)
                    .Replace("CREATE SCHEMA MiniBus", $"CREATE SCHEMA [{SchemaName}]", StringComparison.Ordinal)
                    .Replace("OBJECT_ID(N'MiniBus.Outbox'", $"OBJECT_ID(N'{SchemaName}.Outbox'", StringComparison.Ordinal)
                    .Replace("OBJECT_ID(N'MiniBus.Inbox'", $"OBJECT_ID(N'{SchemaName}.Inbox'", StringComparison.Ordinal)
                    .Replace("N'MiniBus.Outbox'", $"N'{SchemaName}.Outbox'", StringComparison.Ordinal)
                    .Replace("N'MiniBus'", $"N'{SchemaName}'", StringComparison.Ordinal)
                    .Replace("MiniBus.", $"{SchemaName}.", StringComparison.Ordinal);

                await ExecuteNonQueryAsync(script);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await ExecuteNonQueryAsync($"""
                IF OBJECT_ID(N'{SchemaName}.Outbox', N'U') IS NOT NULL
                    DROP TABLE {OutboxTableName};

                IF OBJECT_ID(N'{SchemaName}.Sagas', N'U') IS NOT NULL
                    DROP TABLE {SagaTableName};

                IF OBJECT_ID(N'{SchemaName}.Inbox', N'U') IS NOT NULL
                    DROP TABLE {InboxTableName};

                DROP TABLE IF EXISTS [{SchemaName}].InventoryReservations;
                DROP TABLE IF EXISTS [{SchemaName}].Invoices;

                IF SCHEMA_ID(N'{SchemaName}') IS NOT NULL
                    EXEC(N'DROP SCHEMA [{SchemaName}]');
                """);
        }

        internal async Task ExecuteNonQueryAsync(string commandText)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = commandText;
            await command.ExecuteNonQueryAsync();
        }

        private static bool IsVersionedSchemaScriptName(string? fileName)
        {
            return fileName is { Length: > 4 }
                   && char.IsDigit(fileName[0])
                   && char.IsDigit(fileName[1])
                   && char.IsDigit(fileName[2])
                   && fileName[3] == '-';
        }
    }

    private sealed class SqlServerFactAttribute : FactAttribute
    {
        public SqlServerFactAttribute()
        {
            Timeout = 180_000;

            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable))
                && !DockerSocketIsReachable())
            {
                Skip = "Docker is not reachable, and MINIBUS_SQLSERVER_TEST_CONNECTION_STRING is not set. " +
                       "Start Docker Desktop with linux/amd64 container support or configure an external SQL Server/Azure SQL test connection string.";
            }
        }

        private static bool DockerSocketIsReachable()
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOCKER_HOST")))
            {
                return true;
            }

            return UnixSocketIsReachable("/var/run/docker.sock")
                   || UnixSocketIsReachable(Path.Combine(
                       Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                       ".docker",
                       "run",
                       "docker.sock"))
                   || DefaultDockerNamedPipeIsReachable();
        }

        private static bool DefaultDockerNamedPipeIsReachable()
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }

            try
            {
                using var pipe = new System.IO.Pipes.NamedPipeClientStream(
                    ".",
                    "docker_engine",
                    System.IO.Pipes.PipeDirection.InOut,
                    System.IO.Pipes.PipeOptions.Asynchronous);
                pipe.Connect(250);
                return pipe.IsConnected;
            }
            catch
            {
                return false;
            }
        }

        private static bool UnixSocketIsReachable(string path)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            try
            {
                using var socket = new System.Net.Sockets.Socket(
                    System.Net.Sockets.AddressFamily.Unix,
                    System.Net.Sockets.SocketType.Stream,
                    System.Net.Sockets.ProtocolType.Unspecified);
                var connectTask = socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
                return connectTask.Wait(TimeSpan.FromMilliseconds(250)) && socket.Connected;
            }
            catch
            {
                return false;
            }
        }
    }
}
