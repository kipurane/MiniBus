using System.Diagnostics.Metrics;
using Microsoft.Data.SqlClient;
using System.Collections.Concurrent;
using System.Data.Common;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.Core.ClaimCheck;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Headers;
using MiniBus.Core.Identity;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql.DependencyInjection;
using Testcontainers.MsSql;
using Xunit;

namespace MiniBus.Persistence.Sql.Tests;

public sealed class SqlServerIntegrationTests : IClassFixture<SqlServerIntegrationTests.SqlServerFixture>
{
    private const string ConnectionStringEnvironmentVariable = "MINIBUS_SQLSERVER_TEST_CONNECTION_STRING";
    private const string SqlServerImage = "mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04";
    private readonly SqlServerFixture _fixture;

    public SqlServerIntegrationTests(SqlServerFixture fixture)
    {
        _fixture = fixture;
    }

    [SqlServerFact]
    public async Task SampleAsync_ReportsOnlyConfiguredOutboxScopeAndEligibleAge()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var provider = new ServiceCollection().AddMiniBusSqlPersistence(options =>
        {
            options.SchemaName = database.SchemaName;
            options.ConnectionFactory = database.CreateConnection;
            options.DispatcherEndpointName = "Billing";
            options.OutboxClaimLeaseDuration = TimeSpan.FromSeconds(60);
        }).BuildServiceProvider();
        var health = provider.GetRequiredService<SqlMiniBusOutboxHealth>();
        var values = new Dictionary<string, long>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "MiniBus.Persistence.Sql" && instrument is Gauge<long>)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var tag = Assert.Single(tags.ToArray());
            Assert.Equal("minibus.endpoint", tag.Key);
            Assert.Equal("Billing", tag.Value);
            Assert.Equal(instrument.Name.EndsWith("_time") || instrument.Name.EndsWith("_age")
                ? "s" : "{operation}", instrument.Unit);
            values.Add(instrument.Name, value);
        });
        listener.Start();
        const string prefix = "minibus.sql_outbox.";
        await health.SampleAsync();
        Assert.Equal(7, values.Count);
        Assert.True(values.Remove(prefix + "sample_time", out var observed));
        Assert.True(observed > 0);
        Assert.All(values.Values, value => Assert.Equal(0, value));
        values.Clear();

        await database.ExecuteNonQueryAsync($"""
            DECLARE @now datetimeoffset = SYSUTCDATETIME();
            INSERT INTO {database.OutboxTableName}
                (Id, OutgoingMessageId, EndpointName, IncomingMessageId, OperationKind, MessageType,
                 Body, HeadersJson, CreatedUtc, ClaimedUtc, NextAttemptUtc, QuarantinedUtc, DispatchedUtc)
            SELECT NEWID(), NEWID(), endpoint, NEWID(), 'Send', 'Secret', 0x00, N'[]',
                DATEADD(second, created, @now), DATEADD(second, claimed, @now),
                DATEADD(second, retry, @now), DATEADD(second, quarantine, @now), DATEADD(second, sent, @now)
            FROM (VALUES
                ('Billing', -10, NULL, NULL, NULL, NULL),
                ('Billing', -900, -20, NULL, NULL, NULL),
                ('Billing', -900, -100, NULL, NULL, NULL),
                ('Billing', -900, NULL, 60, NULL, NULL),
                ('Billing', -900, NULL, -30, NULL, NULL),
                ('Billing', -900, NULL, NULL, -90, NULL),
                ('Billing', -900, NULL, NULL, NULL, -120),
                ('Billing', -900, NULL, NULL, NULL, -60),
                ('billing', -900, NULL, NULL, NULL, NULL),
                ('Billing ', -900, NULL, NULL, NULL, NULL)
            ) AS rows(endpoint, created, claimed, retry, quarantine, sent);
            """);
        await health.SampleAsync();
        Assert.Equal(5, values[prefix + "backlog"]);
        Assert.Equal(1, values[prefix + "expired_claims"]);
        Assert.Equal(2, values[prefix + "retries"]);
        Assert.Equal(1, values[prefix + "quarantined"]);
        Assert.InRange(values[prefix + "oldest_eligible_age"], 40, 55);
        Assert.InRange(values[prefix + "sample_time"] - values[prefix + "last_dispatch_time"], 60, 75);
    }

    [SqlServerFact]
    public async Task ValidateSchemaAsync_RequiresRetryUpgradeOnlyForOutboxAndNeverMigrates()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var factory = database.CreateSessionFactory();
        await database.ExecuteNonQueryAsync($"ALTER TABLE {database.OutboxTableName} DROP COLUMN NextAttemptUtc, QuarantinedUtc;");
        await factory.ValidateSchemaAsync(outbox: false, sagas: true);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => factory.ValidateSchemaAsync(true, true));
        Assert.Contains("006-exact-keys.sql", error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => factory.ValidateSchemaAsync(true, true));
        await database.ApplySchemaAsync();
        await factory.ValidateSchemaAsync(true, true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            factory.ValidateSchemaAsync(true, true, new CancellationToken(true)));
    }

    [SqlServerFact]
    public async Task SchemaScript_CanBeAppliedToSqlServer()
    {
        await using var database = await _fixture.CreateDatabaseAsync();

        var inboxExists = await database.ObjectExistsAsync("Inbox");
        var outboxExists = await database.ObjectExistsAsync("Outbox");
        var sagasExists = await database.ObjectExistsAsync("Sagas");

        Assert.True(inboxExists);
        Assert.True(outboxExists);
        Assert.True(sagasExists);
    }

    [SqlServerFact]
    public async Task Outbox_UpgradePreservesPendingAttemptsAndAllowsReplay()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.ExecuteNonQueryAsync($"ALTER TABLE {database.OutboxTableName} DROP COLUMN NextAttemptUtc, QuarantinedUtc;");
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("legacy"), new[] { CreateOutboxOperation() });
        await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET AttemptCount = 12, LastError = 'legacy error';");

        await database.ApplySchemaAsync();
        await database.ApplySchemaAsync();

        var transport = new RecordingOutboxDispatcher();
        Assert.Equal(1, await database.CreateOutboxDispatcher(transport).DispatchPendingAsync());
        Assert.Equal(13, Assert.Single(transport.DispatchedSnapshot).AttemptCount);
    }

    [SqlServerFact]
    public async Task ExactKeys_UpgradePreservesRowsAndSeparatesSimilarIdentities()
    {
        foreach (var collation in new[] { "Latin1_General_100_CI_AI", "Latin1_General_100_CS_AS" })
        {
            await using var db = await _fixture.CreateDatabaseAsync(o => o.DispatcherEndpointName = "Cafe", schema005Collation: collation);
            await db.ExecuteNonQueryAsync($"""
                INSERT {db.InboxTableName} (EndpointName, MessageId, ProcessedUtc, HeadersJson)
                VALUES ('Billing', 'old', SYSUTCDATETIME(), N'null');
                """);
            var sagas = db.CreateSagaPersistence();
            var old = CreateSagaData("old");
            await using (var connection = db.CreateConnection())
            {
                await connection.OpenAsync();
                await using var seed = connection.CreateCommand();
                seed.CommandText = $"""
                    INSERT {db.SagaTableName} (Id, DataType, CorrelationId, Data, CreatedUtc, UpdatedUtc)
                    VALUES (@id, @type, 'old', @body, SYSUTCDATETIME(), SYSUTCDATETIME());
                    """;
                seed.Parameters.AddWithValue("@id", old.Id);
                seed.Parameters.AddWithValue("@type", typeof(TestSagaData).AssemblyQualifiedName);
                seed.Parameters.AddWithValue("@body", JsonSerializer.SerializeToUtf8Bytes(old));
                await seed.ExecuteNonQueryAsync();
            }
            var unready = await Assert.ThrowsAsync<SagaPersistenceException>(() => sagas.CreateAsync(CreateSagaData("OLD")));
            Assert.Equal(51006, Assert.IsType<SqlException>(unready.InnerException).Number);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.CreateSessionFactory().ValidateSchemaAsync(true, true));
            await using (var legacy = await db.CreateSessionAsync())
            {
                var error = await Assert.ThrowsAsync<SqlException>(() => legacy.TryBeginAsync(db.CreateInboxMessage("OLD")));
                Assert.Equal(51006, error.Number);
            }
            await using var reader = await db.CreateSessionAsync();
            for (var pass = 0; pass < 2; pass++)
            {
                await db.ApplySchemaAsync();
                await db.CreateSessionFactory().ValidateSchemaAsync(true, true);
                Assert.True(await reader.IsProcessedAsync(db.CreateInboxMessage("old")));
                Assert.Equal(old.Id, (await sagas.LoadAsync<TestSagaData>("old"))!.Data.Id);
            }

            await db.ExecuteNonQueryAsync($"UPDATE {db.SagaTableName} SET DataType = LOWER(DataType);");
            Assert.Null(await sagas.LoadAsync<TestSagaData>("old"));
            await sagas.CreateAsync(CreateSagaData("old"));
            Assert.NotEqual(old.Id, (await sagas.LoadAsync<TestSagaData>("old"))!.Data.Id);

            string[] keys = ["Cafe", "cafe", "Café", "Cafe "];
            foreach (var key in keys)
            {
                foreach (var input in new[] { db.CreateInboxMessage(key), db.CreateInboxMessage("same") with { EndpointName = key } })
                {
                    Assert.False(await reader.IsProcessedAsync(input));
                    await using var session = await db.CreateSessionAsync();
                    Assert.True(await session.TryBeginAsync(input));
                    await session.CommitAsync(input, [CreateOutboxOperation()]);
                    Assert.True(await reader.IsProcessedAsync(input));
                    await using var duplicate = await db.CreateSessionAsync();
                    Assert.False(await duplicate.TryBeginAsync(input));
                }

                Assert.Null(await sagas.LoadAsync<TestSagaData>(key));
                await sagas.CreateAsync(CreateSagaData(key));
                var loaded = await sagas.LoadAsync<TestSagaData>(key);
                Assert.Equal(key, loaded!.Data.CorrelationId);
                loaded.Data.Status = key;
                await sagas.SaveAsync(loaded.Data, loaded.Version);
                await Assert.ThrowsAsync<SagaPersistenceException>(() => sagas.CreateAsync(CreateSagaData(key)));
            }
            var neighbor = await sagas.LoadAsync<TestSagaData>("Cafe ");
            var stale = await Assert.ThrowsAsync<SagaPersistenceException>(() =>
                sagas.SaveAsync(CreateSagaData("Cafe"), neighbor!.Version));
            Assert.Contains("stale version", stale.Message);
            var missing = await Assert.ThrowsAsync<SagaPersistenceException>(() =>
                sagas.CompleteAsync(CreateSagaData("Cafe  "), neighbor!.Version));
            Assert.Contains("does not exist", missing.Message);
            foreach (var key in keys)
            {
                var current = await sagas.LoadAsync<TestSagaData>(key);
                Assert.Equal(key, current!.Data.Status);
                Assert.False(current.Data.IsCompleted);
            }
            var claimed = Assert.Single(await db.CreateOutboxStore().ClaimPendingAsync(20));
            Assert.Equal("Cafe", await db.QueryScalarAsync<string>($"SELECT EndpointName FROM {db.OutboxTableName} WHERE Id = @Id", claimed.Id));
        }
    }

    [SqlServerFact]
    public async Task ExactKeys_RejectsTruncationAndProtectsOnlyTheMatchingReservation()
    {
        await using var db = await _fixture.CreateDatabaseAsync(o => o.InboxRetention = TimeSpan.FromDays(1));
        var key = new string('a', 200);
        var sagas = db.CreateSagaPersistence();
        await sagas.CreateAsync(CreateSagaData(key));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sagas.LoadAsync<TestSagaData>(key + "x"));
        await using var reader = await db.CreateSessionAsync();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => reader.TryBeginAsync(db.CreateInboxMessage(key + " ")));

        foreach (var id in new[] { "hold", "hold " })
        {
            await using var session = await db.CreateSessionAsync();
            var input = db.CreateInboxMessage(id) with { ProcessedUtc = DateTimeOffset.UtcNow.AddDays(-2) };
            await session.CommitAsync(input, id == "hold" ? [CreateOutboxOperation()] : []);
        }
        Assert.Equal(1, await db.CreateOutboxStore().CleanupAsync());
        Assert.True(await reader.IsProcessedAsync(db.CreateInboxMessage("hold")));
        Assert.False(await reader.IsProcessedAsync(db.CreateInboxMessage("hold ")));
    }

    [SqlServerFact]
    public async Task HandlerIds_DisambiguatePipesAndPreserveStoredAndOrdinaryIds()
    {
        (string First, string Second)? previous = null;
        for (var run = 0; run < 2; run++)
        {
            await using var db = await _fixture.CreateDatabaseAsync(schema005Collation: "Latin1_General_100_CI_AS");
            await using var connection = db.CreateConnection();
            await connection.OpenAsync();
            await using var seed = connection.CreateCommand();
            seed.CommandText = $"""
                INSERT INTO {db.OutboxTableName}
                    (Id, OutgoingMessageId, EndpointName, IncomingMessageId, OperationKind,
                     MessageType, Body, HeadersJson, CreatedUtc)
                VALUES (NEWID(), 'legacy', 'Billing', 'old|input', 'Send', @type, 0x7B7D, @headers, SYSUTCDATETIME())
                """;
            seed.Parameters.AddWithValue("@type", typeof(TestCommand).AssemblyQualifiedName);
            seed.Parameters.AddWithValue("@headers", "{}");
            await seed.ExecuteNonQueryAsync();
            await db.ApplySchemaAsync();

            async Task<string> Commit(string endpoint, string id)
            {
                await using var session = await db.CreateSessionAsync();
                await session.CommitAsync(db.CreateInboxMessage(id) with { EndpointName = endpoint }, [CreateOutboxOperation()]);
                await using var query = connection.CreateCommand();
                query.CommandText = $"SELECT OutgoingMessageId FROM {db.OutboxTableName} WHERE IncomingMessageId = @Id";
                query.Parameters.AddWithValue("@Id", id);
                return Assert.IsType<string>(await query.ExecuteScalarAsync());
            }

            var first = await Commit("Billing", "EU|123");
            var second = await Commit("Billing|EU", "123");
            Assert.NotEqual(first, second);
            Assert.StartsWith("v2-", first);
            Assert.StartsWith("v2-", second);
            if (previous.HasValue)
            {
                Assert.Equal(previous.Value, (first, second));
            }
            previous = (first, second);
            var ordinary = await Commit("Billing", "ordinary");
            var text = $"Billing|ordinary|0|Send|{typeof(TestCommand).AssemblyQualifiedName}";
            Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(text))), ordinary);

            var store = db.CreateOutboxStore();
            var rows = await store.ClaimPendingAsync(10);
            Assert.Equal(new[] { first, second, ordinary, "legacy" }.Order(), rows.Select(r => r.OutgoingMessageId).Order());
            await db.ExecuteNonQueryAsync($"UPDATE {db.OutboxTableName} SET ClaimedUtc = DATEADD(day, -1, SYSUTCDATETIME());");
            var replay = await store.ClaimPendingAsync(10);
            Assert.Equal(rows.Select(r => r.OutgoingMessageId).Order(), replay.Select(r => r.OutgoingMessageId).Order());
        }
    }

    [SqlServerFact]
    public async Task Inbox_RecordsProcessedMessagesAndDetectsDuplicates()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var session = await database.CreateSessionAsync();
        var message = database.CreateInboxMessage("message-1");

        Assert.False(await session.IsProcessedAsync(message));

        await session.CommitAsync(message, Array.Empty<MiniBusOutboxOperation>());

        await using var verificationSession = await database.CreateSessionAsync();
        Assert.True(await verificationSession.IsProcessedAsync(message));
    }

    [SqlServerFact]
    public async Task TryBeginAsync_BlocksConcurrentDuplicateUntilCurrentAttemptReleasesTheInboxRow()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var message = database.CreateInboxMessage("message-concurrent-begin");
        var firstSession = await database.CreateSessionAsync();
        var secondSession = await database.CreateSessionAsync();

        try
        {
            Assert.True(await firstSession.TryBeginAsync(message));

            using var beginCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var secondBeginTask = secondSession.TryBeginAsync(message, beginCancellation.Token);
            var prematureCompletion = await Task.WhenAny(
                secondBeginTask,
                Task.Delay(TimeSpan.FromMilliseconds(200), beginCancellation.Token));

            Assert.NotSame(secondBeginTask, prematureCompletion);

            await firstSession.DisposeAsync();
            firstSession = NullPersistenceSession.Instance;

            Assert.True(await secondBeginTask);

            await secondSession.CommitAsync(message, Array.Empty<MiniBusOutboxOperation>(), beginCancellation.Token);
            secondSession = NullPersistenceSession.Instance;

            await using var verificationSession = await database.CreateSessionAsync();
            Assert.False(await verificationSession.TryBeginAsync(message));
        }
        finally
        {
            await firstSession.DisposeAsync();
            await secondSession.DisposeAsync();
        }
    }

    [SqlServerFact]
    public async Task Commit_CapturesOutboxOperations()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var session = await database.CreateSessionAsync();
        var operation = CreateOutboxOperation();

        await session.CommitAsync(
            database.CreateInboxMessage("message-with-outbox"),
            new[] { operation });

        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT OperationKind, MessageType, HeadersJson, OutgoingMessageId
            FROM {database.OutboxTableName};
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(MiniBusOutboxOperationKind.Send.ToString(), reader.GetString(0));
        Assert.Contains(nameof(TestCommand), reader.GetString(1), StringComparison.Ordinal);
        Assert.Contains("correlation-1", reader.GetString(2), StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(reader.GetString(3)));
        Assert.False(await reader.ReadAsync());
    }

    [SqlServerFact]
    public async Task Outbox_StableAndLegacyIdentitiesResolveFromPersistedRows()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var identities = new MiniBusMessageIdentityRegistry()
            .Map<TestCommand>("billing.command", "Legacy.Command, Legacy.Contracts");
        var serializer = new SqlOutboxOperationSerializer(new JsonMessageSerializer(), messageIdentities: identities);
        var options = new MiniBusSqlPersistenceOptions
        {
            SchemaName = database.SchemaName,
            ConnectionFactory = database.CreateConnection
        };
        var factory = new SqlMiniBusPersistenceSessionFactory(
            options, serializer, new SqlSagaDataSerializer(new JsonMessageSerializer()), new NoopSqlMiniBusOutboxDispatchSignal());
        await using (var session = await factory.CreateAsync())
        {
            await session.CommitAsync(database.CreateInboxMessage("stable-id"), new[] { CreateOutboxOperation() });
        }
        await using (var legacySession = await database.CreateSessionAsync())
        {
            await legacySession.CommitAsync(database.CreateInboxMessage("legacy-id"), new[] { CreateOutboxOperation() });
        }
        await using (var aliasSession = await database.CreateSessionAsync())
        {
            await aliasSession.CommitAsync(database.CreateInboxMessage("alias-id"), new[] { CreateOutboxOperation() });
        }
        await using (var connection = database.CreateConnection())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                UPDATE {database.OutboxTableName}
                SET MessageType = 'Legacy.Command, Legacy.Contracts',
                    HeadersJson = @headers
                WHERE IncomingMessageId = 'alias-id';
                """;
            command.Parameters.Add(new SqlParameter("@headers", SqlOutboxOperationSerializer.SerializeHeaders(
                new Dictionary<string, string> { [MiniBusHeaderNames.MessageType] = "Legacy.Command, Legacy.Contracts" })));
            await command.ExecuteNonQueryAsync();
        }

        var store = new SqlMiniBusOutboxStore(options, serializer);
        var claimed = await store.ClaimPendingAsync(10);
        Assert.Equal(3, claimed.Count);
        Assert.All(claimed, item => Assert.Equal(typeof(TestCommand), item.MessageType));
        Assert.Contains(claimed, item => item.Headers[MiniBusHeaderNames.MessageType] == "billing.command");
        Assert.Contains(claimed, item => item.Headers[MiniBusHeaderNames.MessageType] == typeof(TestCommand).AssemblyQualifiedName);
        Assert.Contains(claimed, item => item.Headers[MiniBusHeaderNames.MessageType] == "Legacy.Command, Legacy.Contracts");
    }

    [SqlServerFact]
    public async Task Outbox_ScopedDispatchersClaimOnlyTheirOwnRoutesBeforeBatching()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using (var session = await database.CreateSessionAsync())
        {
            var inventory = database.CreateInboxMessage("reserve") with { EndpointName = "Inventory" };
            var reservation = CreateOutboxOperation() with
            {
                Message = new ReserveStock("sku"),
                MessageType = typeof(ReserveStock)
            };
            await session.CommitAsync(inventory, new[] { reservation });
        }
        await using (var session = await database.CreateSessionAsync())
        {
            await session.CommitAsync(database.CreateInboxMessage("bill"), new[] { CreateOutboxOperation() });
        }

        // Make the foreign retry first in the global queue.
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName}
            SET NextAttemptUtc = DATEADD(day, -1, SYSUTCDATETIME()), AttemptCount = 1, LastError = 'retry'
            WHERE EndpointName = 'Inventory';
            """);

        SqlMiniBusOutboxDispatcher Dispatcher(string endpoint, RecordingOutboxDispatcher route)
        {
            var options = new MiniBusSqlPersistenceOptions
            {
                SchemaName = database.SchemaName,
                ConnectionFactory = database.CreateConnection,
                DispatcherEndpointName = endpoint,
                DispatcherBatchSize = 1
            };
            var store = new SqlMiniBusOutboxStore(options, new SqlOutboxOperationSerializer(new JsonMessageSerializer()));
            return new SqlMiniBusOutboxDispatcher(store, route, options);
        }

        var billingRoutes = new AzureServiceBusTransportRoutes();
        billingRoutes.MapCommand<TestCommand>("billing-commands");
        var billingTransport = new RecordingOutboxDispatcher();
        var billing = Dispatcher("Billing", billingTransport);
        Assert.Equal(1, await billing.DispatchPendingAsync());
        var billed = Assert.Single(billingTransport.DispatchedSnapshot);
        Assert.Equal("billing-commands", billingRoutes.GetCommandQueue(billed.MessageType));
        Assert.Single(await database.QueryStringsAsync($"""
            SELECT IncomingMessageId FROM {database.OutboxTableName}
            WHERE EndpointName = 'Inventory' AND AttemptCount = 1 AND LastError = 'retry'
                AND ClaimedUtc IS NULL AND DispatchedUtc IS NULL;
            """));

        var inventoryRoutes = new AzureServiceBusTransportRoutes();
        inventoryRoutes.MapCommand<ReserveStock>("stock-reservations");
        var inventoryTransport = new RecordingOutboxDispatcher();
        Assert.Equal(1, await Dispatcher("Inventory", inventoryTransport).DispatchPendingAsync());
        var retried = Assert.Single(inventoryTransport.DispatchedSnapshot);
        Assert.Equal("stock-reservations", inventoryRoutes.GetCommandQueue(retried.MessageType));
        Assert.Equal(2, retried.AttemptCount);
    }

    [SqlServerFact]
    public async Task Outbox_ExpiredClaimsRequireExactEndpointUnlessUnscoped()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        foreach (var endpoint in new[] { "Billing", "billing", "Billing " })
        {
            await using var session = await database.CreateSessionAsync();
            var inbox = database.CreateInboxMessage(Guid.NewGuid().ToString()) with { EndpointName = endpoint };
            await session.CommitAsync(inbox, new[] { CreateOutboxOperation() });
        }

        var unscoped = database.CreateOutboxStore();
        Assert.Equal(3, (await unscoped.ClaimPendingAsync(10)).Count);
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName} SET ClaimedUtc = DATEADD(day, -1, SYSUTCDATETIME());
            """);
        var scoped = new SqlMiniBusOutboxStore(new MiniBusSqlPersistenceOptions
        {
            SchemaName = database.SchemaName,
            ConnectionFactory = database.CreateConnection,
            DispatcherEndpointName = "Billing"
        }, new SqlOutboxOperationSerializer(new JsonMessageSerializer()));

        Assert.Equal(2, Assert.Single(await scoped.ClaimPendingAsync(10)).AttemptCount);
        Assert.Equal("Billing", Assert.Single(await database.QueryStringsAsync($"""
            SELECT EndpointName FROM {database.OutboxTableName} WHERE AttemptCount = 2;
            """)));
        Assert.Equal(2, (await unscoped.ClaimPendingAsync(10)).Count);
    }

    [SqlServerFact]
    public async Task Outbox_ConcurrentDrainStopsAfterMixedBatchAndReplaysStoredSchedule()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options => options.DispatcherMaxConcurrency = 2);
        var due = DateTimeOffset.UtcNow.AddDays(1);
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("parallel"),
        [
            CreateOutboxOperation(),
            CreateOutboxOperation() with { Kind = MiniBusOutboxOperationKind.Schedule, DueTime = due }
        ]);

        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = new ConcurrentBag<MiniBusOutboxStoredOperation>();
        var dispatcher = database.CreateOutboxDispatcher(new CallbackOutboxDispatcher(async row =>
        {
            sends.Add(row);
            if (sends.Count == 2)
            {
                both.TrySetResult();
            }
            await both.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (row.Kind == MiniBusOutboxOperationKind.Schedule)
            {
                throw new IOException("lost acknowledgement");
            }
        }));

        Assert.Equal(1, await dispatcher.DispatchPendingBatchesAsync(3));
        Assert.Equal(2, sends.Count);
        var scheduled = Assert.Single(sends, row => row.Kind == MiniBusOutboxOperationKind.Schedule);
        Assert.Equal(due, scheduled.DueTime);
        Assert.Empty(await database.CreateOutboxStore().ClaimPendingAsync(2));
        await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET NextAttemptUtc = SYSUTCDATETIME() WHERE NextAttemptUtc IS NOT NULL");
        var retry = new RecordingOutboxDispatcher();
        Assert.Equal(1, await database.CreateOutboxDispatcher(retry).DispatchPendingAsync());
        var replay = Assert.Single(retry.DispatchedSnapshot);
        Assert.Equal(scheduled.OutgoingMessageId, replay.OutgoingMessageId);
        Assert.Equal(due, replay.DueTime);
        Assert.Equal(2, replay.AttemptCount);
    }

    [SqlServerFact]
    public async Task Outbox_MixedIdentityBatchDispatchesValidRowsAndCountsDecodeFailures()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using (var session = await database.CreateSessionAsync())
        {
            await session.CommitAsync(database.CreateInboxMessage("valid-id"), new[] { CreateOutboxOperation() });
        }
        await using (var session = await database.CreateSessionAsync())
        {
            await session.CommitAsync(database.CreateInboxMessage("unknown-id"), new[] { CreateOutboxOperation() });
        }
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName}
            SET MessageType = 'unknown.identity'
            WHERE IncomingMessageId = 'unknown-id';
            """);
        var transport = new RecordingOutboxDispatcher();
        var dispatcher = database.CreateOutboxDispatcher(transport);

        var result = await dispatcher.DispatchPendingBatchAsync();

        Assert.Equal(2, result.ClaimedCount);
        Assert.Equal(1, result.DispatchedCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(1, transport.DispatchedCount);
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT AttemptCount, LastError, ClaimedUtc, DispatchedUtc
            FROM {database.OutboxTableName}
            WHERE IncomingMessageId = 'unknown-id';
            """;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.DoesNotContain("unknown.identity", reader.GetString(1), StringComparison.Ordinal);
        Assert.True(reader.IsDBNull(2));
        Assert.True(reader.IsDBNull(3));
    }

    [SqlServerFact]
    public Task Outbox_SingleUnknownIdentityYieldsToWaitingOperation()
    {
        return VerifyProgressAfterFailedBatchAsync(batchSize: 1);
    }

    [SqlServerFact]
    public Task Outbox_FullUnknownIdentityBatchYieldsToWaitingOperation()
    {
        return VerifyProgressAfterFailedBatchAsync(batchSize: 3);
    }

    private async Task VerifyProgressAfterFailedBatchAsync(int batchSize)
    {
        await using var database = await _fixture.CreateDatabaseAsync(options => options.DispatcherBatchSize = batchSize);
        await using (var session = await database.CreateSessionAsync())
        {
            await session.CommitAsync(database.CreateInboxMessage("invalid"),
                Enumerable.Range(0, batchSize).Select(_ => CreateOutboxOperation()).ToArray());
        }
        await using (var session = await database.CreateSessionAsync())
        {
            await session.CommitAsync(database.CreateInboxMessage("waiting"), new[] { CreateOutboxOperation() });
        }
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName}
            SET MessageType = 'unknown.identity', CreatedUtc = DATEADD(day, -1, SYSUTCDATETIME())
            WHERE IncomingMessageId = 'invalid';
            """);
        var transport = new RecordingOutboxDispatcher();
        var dispatcher = database.CreateOutboxDispatcher(transport);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchPendingAsync());
        Assert.Contains("unknown.identity", error.InnerException!.Message, StringComparison.Ordinal);
        Assert.Empty(transport.DispatchedSnapshot);

        Assert.Equal(1, await dispatcher.DispatchPendingAsync());
        Assert.Single(transport.DispatchedSnapshot);
        Assert.Equal(1, await database.CountDispatchedOutboxRowsAsync());
        var deferred = await database.QueryStringsAsync($"""
            SELECT IncomingMessageId FROM {database.OutboxTableName}
            WHERE IncomingMessageId = 'invalid' AND AttemptCount = 1 AND ClaimedUtc IS NULL AND LastError IS NOT NULL
              AND NextAttemptUtc IS NOT NULL AND QuarantinedUtc IS NULL;
            """);
        Assert.Equal(batchSize, deferred.Count);
    }

    [SqlServerFact]
    public async Task Outbox_UnknownIdentityQuarantinesOnFirstFailureWhenLimitIsOne()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options => options.OutboxMaxAttempts = 1);
        await using (var session = await database.CreateSessionAsync())
        {
            await session.CommitAsync(database.CreateInboxMessage("unknown-id"), new[] { CreateOutboxOperation() });
        }
        await using (var connection = database.CreateConnection())
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE {database.OutboxTableName} SET MessageType = 'unknown.identity'";
            await command.ExecuteNonQueryAsync();
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => database.CreateOutboxStore().ClaimPendingAsync(10));
        Assert.Contains("unknown.identity", error.InnerException!.Message, StringComparison.Ordinal);
        Assert.Empty(await database.CreateOutboxStore().ClaimPendingAsync(10));
        await using var verify = database.CreateConnection();
        await verify.OpenAsync();
        await using var query = verify.CreateCommand();
        query.CommandText = $"""
            SELECT AttemptCount, LastError, ClaimedUtc FROM {database.OutboxTableName}
            WHERE QuarantinedUtc IS NOT NULL AND NextAttemptUtc IS NULL AND DispatchedUtc IS NULL;
            """;
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.DoesNotContain("unknown.identity", reader.GetString(1), StringComparison.Ordinal);
        Assert.True(reader.IsDBNull(2));
    }

    [SqlServerFact]
    public async Task Producer_EquivalentSqlNamesAndEmptyHeadersReuseOriginalId()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromDays(1));
        var id = Guid.NewGuid();
        MiniBusOutboxOperation Request() => new(MiniBusOutboxOperationKind.Send,
            new TestCommand(id), typeof(TestCommand), new Dictionary<string, string>(), null);
        await using var connection = db.CreateConnection();
        await connection.OpenAsync();
        await using var first = await connection.BeginTransactionAsync();
        var original = await db.CreateWriter().EnqueueOnceAsync(first, "Api", Request(), key);
        await first.CommitAsync();

        foreach (var (schema, table) in new[]
        {
            (db.SchemaName, "Outbox"),
            (db.SchemaName, "outbox"),
            (db.SchemaName.ToUpperInvariant(), "Outbox")
        })
        {
            // Case-sensitive catalogs may resolve the alternate spelling to a different object.
            if (await db.QueryScalarAsync<int>($"SELECT IIF(OBJECT_ID(N'[{schema}].[{table}]') = OBJECT_ID(N'{db.OutboxTableName}'), 1, 0)") == 0)
            {
                continue;
            }

            var writer = new SqlMiniBusOutboxWriter(
                new MiniBusSqlPersistenceOptions { SchemaName = schema, OutboxTableName = table },
                new SqlOutboxOperationSerializer(new JsonMessageSerializer()));
            await using var retry = await connection.BeginTransactionAsync();
            Assert.Equal(original with { IsDuplicate = true }, await writer.EnqueueOnceAsync(retry, "Api", Request(), key));
            await retry.CommitAsync();
        }
        var row = Assert.Single(await db.CreateOutboxStore().ClaimPendingAsync(10));
        Assert.Equal(original.OutgoingMessageId, row.Headers[MiniBusHeaderNames.MessageId]);
        Assert.DoesNotContain(MiniBusHeaderNames.CorrelationId, row.Headers.Keys);
        Assert.DoesNotContain(MiniBusHeaderNames.CausationId, row.Headers.Keys);
    }

    [SqlServerFact]
    public async Task Producer_RejectsCapturedOperationsBeforeWriting()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        var transformer = new MiniBusClaimCheckMessageTransformer(new JsonMessageSerializer());
        var captured = transformer.Capture(CreateOutboxOperation()) with { Headers = new Dictionary<string, string>() };
        await using var connection = db.CreateConnection();
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromDays(1));
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateWriter().EnqueueOnceAsync(tx, "Api", captured, key));
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateWriter().EnqueueAsync(tx, "Api", captured));
        await tx.CommitAsync();
        Assert.Equal(0, await db.CountRowsAsync(db.OutboxTableName));
        Assert.Equal(0, await db.CountRowsAsync($"[{db.SchemaName}].ProducerKeys"));
    }

    [SqlServerFact]
    public async Task Producer_LocksMissingKeyBeforeUploading()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var first = db.CreateConnection();
        await using var second = db.CreateConnection();
        await first.OpenAsync();
        await second.OpenAsync();
        await using var timeout = new SqlCommand("SET LOCK_TIMEOUT 500", second);
        await timeout.ExecuteNonQueryAsync();
        var gate = new GatedPayloadStore();
        var writer = new SqlMiniBusOutboxWriter(
            new MiniBusSqlPersistenceOptions { SchemaName = db.SchemaName },
            new SqlOutboxOperationSerializer(new JsonMessageSerializer(),
                new MiniBusClaimCheckOptions { Enabled = true, PayloadThresholdBytes = 1 }, gate));
        var op = CreateOutboxOperation();
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromDays(1));
        await using var winner = await first.BeginTransactionAsync();
        var pending = writer.EnqueueOnceAsync(winner, "Api", op, key);
        try
        {
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var contender = await second.BeginTransactionAsync();
            var blocked = await Assert.ThrowsAsync<SqlException>(() =>
                writer.EnqueueOnceAsync(contender, "Api", op, key));
            Assert.Equal(1222, blocked.Number);
            await contender.RollbackAsync();
        }
        finally
        {
            gate.Release.TrySetResult();
            await pending;
        }
        await winner.CommitAsync();
        await using var retry = await second.BeginTransactionAsync();
        Assert.Equal((await pending) with { IsDuplicate = true }, await writer.EnqueueOnceAsync(retry, "Api", op, key));
        await retry.CommitAsync();
        Assert.Single(gate.Store.Writes);
        Assert.Equal(1, await db.CountRowsAsync(db.OutboxTableName));
    }

    private sealed class GatedPayloadStore : IMiniBusClaimCheckPayloadStore
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SqlPersistenceTests.RecordingClaimCheckPayloadStore Store { get; } = new();

        public async Task<MiniBusClaimCheckPayloadReference> WriteAsync(BinaryData payload,
            MiniBusClaimCheckPayloadWriteOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (!Started.TrySetResult())
            {
                throw new InvalidOperationException("Competing producer attempted a second upload.");
            }
            await Release.Task.WaitAsync(cancellationToken);
            return await Store.WriteAsync(payload, options, cancellationToken);
        }

        public Task<BinaryData> ReadAsync(MiniBusClaimCheckPayloadReference reference, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    [SqlServerFact]
    public async Task Producer_ConcurrentRetryWaitsForCommitAndReturnsOriginalId()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await db.CreateBusinessTableAsync();
        await using var first = db.CreateConnection();
        await using var second = db.CreateConnection();
        await first.OpenAsync();
        await second.OpenAsync();
        await using var winner = await first.BeginTransactionAsync();
        await using var retry = await second.BeginTransactionAsync();
        var operation = CreateOutboxOperation();
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromDays(1));
        var result = await db.CreateWriter().EnqueueOnceAsync(winner, "Api", operation, key);
        Assert.False(result.IsDuplicate);
        await db.InsertBusinessRecordAsync(first, winner, 1);
        var pending = db.CreateWriter().EnqueueOnceAsync(retry, "Api", operation, key);
        Assert.False(pending.IsCompleted);
        await winner.CommitAsync();
        Assert.Equal(new SqlProducerEnqueueResult(result.OutgoingMessageId, true), await pending);
        await retry.CommitAsync();
        Assert.Equal(1, await db.CountRowsAsync(db.BusinessTableName));
        Assert.Equal(1, await db.CountRowsAsync(db.OutboxTableName));
        Assert.Equal(result.OutgoingMessageId, Assert.Single(await db.CreateOutboxStore().ClaimPendingAsync(10)).OutgoingMessageId);
    }

    [SqlServerFact]
    public async Task Producer_RollbackReleasesKeyAndExpiryAllowsFreshRequest()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var connection = db.CreateConnection();
        await connection.OpenAsync();
        var writer = db.CreateWriter();
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromHours(1));
        var table = $"[{db.SchemaName}].ProducerKeys";
        await using var first = await connection.BeginTransactionAsync();
        await writer.EnqueueOnceAsync(first, "Api", CreateOutboxOperation(), key);
        await first.RollbackAsync();
        Assert.Equal(0, await db.CountRowsAsync(table));
        Assert.Equal(0, await db.CountRowsAsync(db.OutboxTableName));

        await using var next = await connection.BeginTransactionAsync();
        var operation = CreateOutboxOperation();
        var original = await writer.EnqueueOnceAsync(next, "Api", operation, key);
        Assert.False(original.IsDuplicate);
        await next.CommitAsync();
        Assert.Equal(1, await db.QueryScalarAsync<int>($"SELECT COUNT(*) FROM {table} WHERE DATEDIFF(minute, SYSUTCDATETIME(), ExpiresUtc) BETWEEN 59 AND 60"));
        await db.ExecuteNonQueryAsync($"UPDATE {table} SET ExpiresUtc = SYSUTCDATETIME()");
        await using var expired = await connection.BeginTransactionAsync();
        var fresh = await writer.EnqueueOnceAsync(expired, "Api", CreateOutboxOperation(), key);
        Assert.False(fresh.IsDuplicate);
        Assert.NotEqual(original.OutgoingMessageId, fresh.OutgoingMessageId);
        await expired.CommitAsync();
        Assert.Equal(1, await db.CountRowsAsync(table));
        var rows = await db.CreateOutboxStore().ClaimPendingAsync(10);
        Assert.Equal(2, rows.Count);
        var retained = Assert.Single(rows, row => row.OutgoingMessageId == original.OutgoingMessageId);
        Assert.Equal(operation.Message, JsonSerializer.Deserialize<TestCommand>(retained.Body.ToArray()));
        Assert.Contains(rows, row => row.OutgoingMessageId == fresh.OutgoingMessageId);
    }

    [SqlServerFact]
    public async Task Producer_ValidatesKeysAndSeparatesExactScopes()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var connection = db.CreateConnection();
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        var writer = db.CreateWriter();
        var op = CreateOutboxOperation();
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromDays(1));
        foreach (var invalid in new[]
        {
            key with { Operation = " " },
            key with { Key = "" },
            key with { Key = "p\uD800" },
            key with { Retention = TimeSpan.Zero }
        })
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => writer.EnqueueOnceAsync(tx, "Api", op, invalid));
        }

        await tx.CommitAsync();
        Assert.Equal(0, await db.CountRowsAsync(db.OutboxTableName));
        Assert.Equal(0, await db.CountRowsAsync($"[{db.SchemaName}].ProducerKeys"));
        await using var valid = await connection.BeginTransactionAsync();
        var ids = new HashSet<string>();
        foreach (var (endpoint, scope) in new[] { ("Api", key), ("api", key), ("Api", key with { Operation = "páy" }), ("Api", key with { Key = "p1 " }) })
        {
            var result = await writer.EnqueueOnceAsync(valid, endpoint, op, scope);
            Assert.False(result.IsDuplicate);
            Assert.True(ids.Add(result.OutgoingMessageId));
        }
        await valid.CommitAsync();
        Assert.Equal(4, await db.CountRowsAsync(db.OutboxTableName));
    }

    [SqlServerFact]
    public async Task Producer_OutboxesSharingOneKeyTableHaveIndependentIds()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        var otherTable = $"[{db.SchemaName}].OtherOutbox";
        await db.ExecuteNonQueryAsync($"""
            SELECT TOP (0) Id, OutgoingMessageId, EndpointName, IncomingMessageId, OperationKind,
                MessageType, Body, HeadersJson, CorrelationId, DueTime, CreatedUtc
            INTO {otherTable} FROM {db.OutboxTableName};
            """);
        var other = new SqlMiniBusOutboxWriter(
            new MiniBusSqlPersistenceOptions { SchemaName = db.SchemaName, OutboxTableName = "OtherOutbox" },
            new SqlOutboxOperationSerializer(new JsonMessageSerializer()));
        await using var connection = db.CreateConnection();
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        var op = CreateOutboxOperation();
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromDays(1));
        var first = await db.CreateWriter().EnqueueOnceAsync(tx, "Api", op, key);
        var second = await other.EnqueueOnceAsync(tx, "Api", op, key);
        Assert.NotEqual(first.OutgoingMessageId, second.OutgoingMessageId);
        Assert.Equal(first with { IsDuplicate = true }, await db.CreateWriter().EnqueueOnceAsync(tx, "Api", op, key));
        Assert.Equal(second with { IsDuplicate = true }, await other.EnqueueOnceAsync(tx, "Api", op, key));
        await tx.CommitAsync();
        Assert.Equal(1, await db.CountRowsAsync(db.OutboxTableName));
        Assert.Equal(1, await db.CountRowsAsync(otherTable));
    }

    [SqlServerFact]
    public async Task Producer_LostCommitResponseAfterCleanupReusesIdWithoutAnotherUpload()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        var payloads = new SqlPersistenceTests.RecordingClaimCheckPayloadStore();
        SqlMiniBusOutboxWriter Writer() => new(
            new MiniBusSqlPersistenceOptions { SchemaName = db.SchemaName },
            new SqlOutboxOperationSerializer(new JsonMessageSerializer(),
                new MiniBusClaimCheckOptions { Enabled = true, PayloadThresholdBytes = 1 }, payloads));
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromDays(1));
        var op = CreateOutboxOperation();
        var command = (TestCommand)op.Message;
        await using (var connection = db.CreateConnection())
        {
            await connection.OpenAsync();
            await using var tx = await connection.BeginTransactionAsync();
            await Writer().EnqueueOnceAsync(tx, "Api", op, key);
            await tx.CommitAsync();
        }

        Assert.Single(payloads.Writes);
        var original = Assert.Single(await db.CreateOutboxStore().ClaimPendingAsync(10));
        await db.ExecuteNonQueryAsync($"DELETE FROM {db.OutboxTableName}");
        await using var retry = db.CreateConnection();
        await retry.OpenAsync();
        await using var transaction = await retry.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Writer().EnqueueOnceAsync(transaction, "Api", CreateOutboxOperation(), key));
        Assert.Single(payloads.Writes);
        Assert.Equal(0, await db.CountRowsAsync(db.OutboxTableName));
        var headers = op.Headers.Reverse().ToDictionary();
        headers[MiniBusHeaderNames.MessageId] = "ignored";
        var repeated = op with { Message = new TestCommand(command.Id), Headers = headers };
        var result = await Writer().EnqueueOnceAsync(transaction, "Api", repeated, key with { Retention = TimeSpan.FromHours(2) });
        Assert.Equal(new SqlProducerEnqueueResult(original.OutgoingMessageId, true), result);
        await transaction.CommitAsync();
        Assert.Single(payloads.Writes);
        Assert.Equal(0, await db.CountRowsAsync(db.OutboxTableName));
    }

    [SqlServerFact]
    public async Task Producer_ConflictingRequestsLeaveOriginalAndTransactionIntact()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var connection = db.CreateConnection();
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        var key = new SqlProducerKey("pay", "p1", TimeSpan.FromDays(1));
        var writer = db.CreateWriter();
        var op = CreateOutboxOperation();
        var original = await writer.EnqueueOnceAsync(tx, "Api", op, key);
        var changed = new Dictionary<string, string>(op.Headers) { [MiniBusHeaderNames.CorrelationId] = "changed" };
        foreach (var conflict in new[]
        {
            CreateOutboxOperation(),
            op with { Headers = changed },
            op with { Kind = MiniBusOutboxOperationKind.Publish },
            op with { MessageType = typeof(OtherCommand), Message = new OtherCommand(((TestCommand)op.Message).Id) }
        })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EnqueueOnceAsync(tx, "Api", conflict, key));
        }
        Assert.Equal(original with { IsDuplicate = true }, await writer.EnqueueOnceAsync(tx, "Api", op, key));
        var scheduled = op with { Kind = MiniBusOutboxOperationKind.Schedule, DueTime = DateTimeOffset.UtcNow };
        var later = key with { Operation = "schedule" };
        var scheduleResult = await writer.EnqueueOnceAsync(tx, "Api", scheduled, later);
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EnqueueOnceAsync(tx, "Api",
            scheduled with { DueTime = scheduled.DueTime.Value.AddSeconds(1) }, later));
        Assert.Equal(scheduleResult with { IsDuplicate = true }, await writer.EnqueueOnceAsync(tx, "Api", scheduled, later));
        await tx.CommitAsync();
        Assert.Equal(2, await db.CountRowsAsync(db.OutboxTableName));
    }

    private sealed record OtherCommand(Guid Id) : ICommand;

    [SqlServerFact]
    public async Task Producer_CommitPersistsBusinessDataAndDistinctOperationsWithoutInbox()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.CreateBusinessTableAsync();
        using var services = new ServiceCollection()
            .AddSingleton<IMessageSerializer, JsonMessageSerializer>()
            .AddMiniBusSqlPersistence(database.ConnectionString, options => options.SchemaName = database.SchemaName)
            .BuildServiceProvider();
        var writer = services.GetRequiredService<SqlMiniBusOutboxWriter>();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var send = CreateOutboxOperation();
        var due = DateTimeOffset.UtcNow.AddMinutes(10);
        var first = await writer.EnqueueAsync(transaction, "Api", send);
        var second = await writer.EnqueueAsync(transaction, "Api", send);
        await writer.EnqueueAsync(transaction, "Api", send with
        {
            Kind = MiniBusOutboxOperationKind.Publish,
            Message = new TestEvent(),
            MessageType = typeof(TestEvent)
        });
        await writer.EnqueueAsync(transaction, "Api", send with { Kind = MiniBusOutboxOperationKind.Schedule, DueTime = due });
        await database.InsertBusinessRecordAsync(connection, transaction, id: 1);
        await transaction.CommitAsync();

        Assert.NotEqual(first, second);
        Assert.Equal(1, await database.CountRowsAsync(database.BusinessTableName));
        Assert.Equal(0, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(4, await database.QueryScalarAsync<int>($"""
            SELECT COUNT(*) FROM {database.OutboxTableName}
            WHERE EndpointName = 'Api' AND IncomingMessageId = OutgoingMessageId
              AND IncomingMessageId LIKE 'producer:%' AND CorrelationId = 'correlation-1';
            """));
        var rows = await database.CreateOutboxStore().ClaimPendingAsync(10);
        Assert.Contains(rows, row => row.OutgoingMessageId == first && row.Kind == MiniBusOutboxOperationKind.Send);
        Assert.Contains(rows, row => row.OutgoingMessageId == second);
        Assert.Contains(rows, row => row.Kind == MiniBusOutboxOperationKind.Publish && row.MessageType == typeof(TestEvent));
        Assert.Contains(rows, row => row.Kind == MiniBusOutboxOperationKind.Schedule && row.DueTime == due);
        Assert.All(rows, row => Assert.Equal(row.OutgoingMessageId, row.Headers[MiniBusHeaderNames.MessageId]));
    }

    [SqlServerFact]
    public async Task Producer_RollbackDiscardsBusinessDataAndOutgoingWork()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.CreateBusinessTableAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await database.InsertBusinessRecordAsync(connection, transaction, id: 1);
        await database.CreateWriter().EnqueueAsync(transaction, "Worker", CreateOutboxOperation());
        await transaction.RollbackAsync();

        Assert.Equal(0, await database.CountRowsAsync(database.BusinessTableName));
        Assert.Equal(0, await database.CountRowsAsync(database.OutboxTableName));
        Assert.Equal(0, await database.CountRowsAsync(database.InboxTableName));
    }

    [SqlServerFact]
    public async Task Producer_RejectsInvalidOrCancelledWritesWithoutTakingOwnership()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var writer = database.CreateWriter();
        var send = CreateOutboxOperation();
        await Assert.ThrowsAsync<ArgumentException>(() => writer.EnqueueAsync(transaction, " ", send));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => writer.EnqueueAsync(transaction, new string('a', 201), send));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.EnqueueAsync(transaction, "Api",
            send with { Kind = MiniBusOutboxOperationKind.Schedule }));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.EnqueueAsync(transaction, "Api",
            send with { Headers = new Dictionary<string, string> { ["MiniBus.OriginalMessageId"] = "old" } }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            writer.EnqueueAsync(transaction, "Api", send, new CancellationToken(true)));
        await transaction.CommitAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EnqueueAsync(transaction, "Api", send));
        Assert.Equal(0, await database.CountRowsAsync(database.OutboxTableName));
    }

    [SqlServerFact]
    public async Task Recovery_RequiresPermissionCurrentPreviewConfirmationReasonAndDurableAudit()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options => options.OutboxMaxAttempts = 1);
        await database.InstallRecoveryAsync();
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("repair"), new[] { CreateOutboxOperation(), CreateOutboxOperation() });
        var store = database.CreateOutboxStore();
        var rows = await store.ClaimPendingAsync(2);
        Assert.Equal(2, rows.Count);
        var id = rows.First().Id;
        var recover = $"EXEC {database.SchemaName}.RecoverOutbox @Id";
        var audit = $"{database.SchemaName}.OutboxRecovery";
        var denied = await Assert.ThrowsAsync<SqlException>(() =>
            database.QueryScalarAsync<Guid>($"EXECUTE AS USER = 'guest'; {recover}; REVERT;", id));
        Assert.Equal(229, denied.Number);
        Assert.Equal(51001, (await Assert.ThrowsAsync<SqlException>(() => database.QueryScalarAsync<Guid>(recover, id))).Number);

        foreach (var row in rows)
        {
            Assert.True(await store.TryMarkFailedAsync(row.Id, row.AttemptCount, new TimeoutException()));
        }

        var ticket = await database.QueryScalarAsync<Guid>(recover, id);
        var confirm = $"{recover}, '{ticket}', 1, N'INC-42 route repaired'";
        foreach (var arguments in new[] { "NULL, 1, 'reason'", $"'{ticket}', 0, 'reason'", $"'{ticket}', 1, '  '" })
        {
            var invalid = await Assert.ThrowsAsync<SqlException>(() =>
                database.QueryScalarAsync<string>($"{recover}, {arguments}", id));
            Assert.Equal(51002, invalid.Number);
        }
        Assert.Equal(51003, (await Assert.ThrowsAsync<SqlException>(() =>
            database.QueryScalarAsync<string>(confirm, rows.Last().Id))).Number);
        Assert.Empty(await store.ClaimPendingAsync(2));

        await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET CorrelationId = 'changed' WHERE Id = @Id;",
            new SqlParameter("@Id", id));
        Assert.Equal("Conflict", await database.QueryScalarAsync<string>(confirm, id));
        Assert.Equal("Conflict", await database.QueryScalarAsync<string>($"SELECT Outcome FROM {audit} WHERE Ticket = @Id", ticket));
        Assert.Empty(await store.ClaimPendingAsync(2));

        ticket = await database.QueryScalarAsync<Guid>(recover, id);
        confirm = $"{recover}, '{ticket}', 1, N'INC-42 route repaired'";
        await database.ExecuteNonQueryAsync($"ALTER TABLE {audit} ADD CONSTRAINT RejectRelease CHECK (Outcome <> 'Requeued');");
        Assert.Equal(547, (await Assert.ThrowsAsync<SqlException>(() => database.QueryScalarAsync<string>(confirm, id))).Number);
        Assert.Empty(await store.ClaimPendingAsync(2));
        await database.ExecuteNonQueryAsync($"ALTER TABLE {audit} DROP CONSTRAINT RejectRelease;");
        Assert.Equal("Requeued", await database.QueryScalarAsync<string>(confirm, id));
        Assert.Equal(51003, (await Assert.ThrowsAsync<SqlException>(() => database.QueryScalarAsync<string>(confirm, id))).Number);
        Assert.Equal(id, Assert.Single(await store.ClaimPendingAsync(2)).Id);
    }

    [SqlServerFact]
    public async Task Recovery_AfterAcceptedSendAndLostClaimReplaysSameIdAndReceiverDetectsDuplicate()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options => options.OutboxMaxAttempts = 2);
        await database.InstallRecoveryAsync();
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("crash"), new[] { CreateOutboxOperation() });
        var store = database.CreateOutboxStore();
        var broker = new RecordingOutboxDispatcher();
        var first = Assert.Single(await store.ClaimPendingAsync(1));
        await broker.DispatchAsync(first);
        Assert.Equal(1, broker.DispatchedCount);
        var incoming = database.CreateInboxMessage(first.OutgoingMessageId);
        await using (var receiver = await database.CreateSessionAsync())
        {
            Assert.True(await receiver.TryBeginAsync(incoming));
            await receiver.CommitAsync(incoming, Array.Empty<MiniBusOutboxOperation>());
        }

        // Crash before marking dispatch. The next worker encounters an outage.
        Assert.Equal(0, await database.CountDispatchedOutboxRowsAsync());
        Assert.Empty(await store.ClaimPendingAsync(1));
        await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET ClaimedUtc = DATEADD(minute, -6, SYSUTCDATETIME());");
        var retry = Assert.Single(await store.ClaimPendingAsync(1));
        Assert.True(await store.TryMarkFailedAsync(retry.Id, retry.AttemptCount, new TimeoutException()));
        Assert.Empty(await store.ClaimPendingAsync(1));

        var recover = $"EXEC {database.SchemaName}.RecoverOutbox @Id";
        var ticket = await database.QueryScalarAsync<Guid>(recover, first.Id);
        Assert.Equal("Requeued", await database.QueryScalarAsync<string>($"{recover}, '{ticket}', 1, 'INC-43 fixed'", first.Id));
        Assert.Equal(first.OutgoingMessageId, await database.QueryScalarAsync<string>($"""
            SELECT OutgoingMessageId FROM {database.SchemaName}.OutboxRecovery
            WHERE Id = @Id AND Outcome = 'Requeued' AND AttemptCount = 2 AND OperatorLogin = ORIGINAL_LOGIN()
              AND DecisionUtc IS NOT NULL AND Reason = 'INC-43 fixed' AND EndpointName = 'Billing';
            """, first.Id));

        Assert.Equal(1, await database.CreateOutboxDispatcher(broker).DispatchPendingAsync());
        Assert.Equal(2, broker.DispatchedCount);
        var replay = broker.DispatchedSnapshot.Last();
        Assert.Equal(first.Id, replay.Id);
        Assert.Equal(3, replay.AttemptCount);
        Assert.Equal(first.OutgoingMessageId, replay.OutgoingMessageId);
        Assert.Equal(first.Body.ToArray(), replay.Body.ToArray());
        Assert.Equal(1, await database.CountDispatchedOutboxRowsAsync());
        await using var duplicate = await database.CreateSessionAsync();
        Assert.False(await duplicate.TryBeginAsync(database.CreateInboxMessage(replay.OutgoingMessageId)));
    }

    [SqlServerFact]
    public async Task Producer_AmbiguousDispatchRetriesSameCommittedOperation()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.CreateBusinessTableAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await database.InsertBusinessRecordAsync(connection, transaction, id: 1);
        var id = await database.CreateWriter().EnqueueAsync(transaction, "Worker", CreateOutboxOperation());
        await transaction.CommitAsync();

        var accepted = new List<MiniBusOutboxStoredOperation>();
        var dispatcher = database.CreateOutboxDispatcher(new CallbackOutboxDispatcher(operation =>
        {
            accepted.Add(operation);
            return accepted.Count == 1 ? Task.FromException(new TimeoutException()) : Task.CompletedTask;
        }));
        Assert.Equal(new SqlMiniBusOutboxDispatchResult(1, 0, 1), await dispatcher.DispatchPendingBatchAsync());
        Assert.Equal(0, await database.CountDispatchedOutboxRowsAsync());
        await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET NextAttemptUtc = SYSUTCDATETIME();");
        Assert.Equal(1, await dispatcher.DispatchPendingAsync());
        Assert.Equal(2, accepted.Count);
        Assert.All(accepted, row => Assert.Equal(id, row.OutgoingMessageId));
        Assert.Equal(accepted[0].Id, accepted[1].Id);
        Assert.Equal(accepted[0].Body.ToArray(), accepted[1].Body.ToArray());
        Assert.Equal(2, accepted[1].AttemptCount);
        Assert.Equal(1, await database.CountDispatchedOutboxRowsAsync());
        Assert.Equal(1, await database.CountRowsAsync(database.BusinessTableName));
    }

    [SqlServerFact]
    public async Task Commit_CanUseApplicationOwnedTransaction()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.CreateBusinessTableAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var factory = database.CreateSessionFactory();
        await using var session = factory.CreateForTransaction(connection, transaction);

        await database.InsertBusinessRecordAsync(connection, transaction, id: 1);
        await session.CommitAsync(
            database.CreateInboxMessage("message-shared-transaction"),
            new[] { CreateOutboxOperation() });

        await transaction.CommitAsync();

        Assert.Equal(1, await database.CountRowsAsync(database.BusinessTableName));
        Assert.Equal(1, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(1, await database.CountRowsAsync(database.OutboxTableName));
    }

    [SqlServerFact]
    public async Task Commit_DoesNotCompleteApplicationOwnedTransaction()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.CreateBusinessTableAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var factory = database.CreateSessionFactory();
        await using var session = factory.CreateForTransaction(connection, transaction);

        await database.InsertBusinessRecordAsync(connection, transaction, id: 1);
        await session.CommitAsync(
            database.CreateInboxMessage("message-shared-rollback"),
            new[] { CreateOutboxOperation() });

        await transaction.RollbackAsync();

        Assert.Equal(0, await database.CountRowsAsync(database.BusinessTableName));
        Assert.Equal(0, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(0, await database.CountRowsAsync(database.OutboxTableName));
    }

    [SqlServerFact]
    public async Task CreateForTransaction_RejectsInvalidTransactionOwnership()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var otherConnection = database.CreateConnection();
        await otherConnection.OpenAsync();
        await using var otherTransaction = await otherConnection.BeginTransactionAsync();
        var factory = database.CreateSessionFactory();

        var exception = Assert.Throws<InvalidOperationException>(
            () => factory.CreateForTransaction(connection, otherTransaction));

        Assert.Contains("provided DbConnection", exception.Message, StringComparison.Ordinal);
    }

    [SqlServerFact]
    public async Task OutboxStore_ClaimsAndUpdatesDispatchState()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var session = await database.CreateSessionAsync();

        await session.CommitAsync(
            database.CreateInboxMessage("message-for-claim"),
            new[] { CreateOutboxOperation() });

        var store = database.CreateOutboxStore();
        var pendingId = Guid.Parse(Assert.Single(await database.QueryStringsAsync(
            $"SELECT CONVERT(nvarchar(36), Id) FROM {database.OutboxTableName};")));
        Assert.False(await store.TryMarkDispatchedAsync(pendingId, 0));
        Assert.False(await store.TryMarkFailedAsync(pendingId, 0, new InvalidOperationException("unclaimed")));

        var operations = await store.ClaimPendingAsync(batchSize: 10);
        var operation = Assert.Single(operations);

        Assert.Equal(pendingId, operation.Id);
        Assert.Equal(1, operation.AttemptCount);
        Assert.False(string.IsNullOrWhiteSpace(operation.OutgoingMessageId));

        Assert.True(await store.TryMarkDispatchedAsync(operation.Id, operation.AttemptCount));
        var dispatchedUtc = await database.QueryScalarAsync<DateTimeOffset?>(
            $"SELECT DispatchedUtc FROM {database.OutboxTableName} WHERE Id = @Id;",
            operation.Id);

        Assert.NotNull(dispatchedUtc);
    }

    [SqlServerFact]
    public async Task OutboxStore_ReusesDeterministicOutgoingMessageIdAcrossReplay()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var session = await database.CreateSessionAsync();

        await session.CommitAsync(
            database.CreateInboxMessage("message-for-replay"),
            new[] { CreateOutboxOperation() });

        var store = database.CreateOutboxStore();
        var firstClaim = Assert.Single(await store.ClaimPendingAsync(batchSize: 10));

        var error = new InvalidOperationException("transport failed");
        Assert.True(await store.TryMarkFailedAsync(firstClaim.Id, firstClaim.AttemptCount, error));
        Assert.False(await store.TryMarkDispatchedAsync(firstClaim.Id, firstClaim.AttemptCount));
        Assert.False(await store.TryMarkFailedAsync(firstClaim.Id, firstClaim.AttemptCount, error));

        Assert.Empty(await store.ClaimPendingAsync(batchSize: 10));
        await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET NextAttemptUtc = SYSUTCDATETIME();");
        var secondClaim = Assert.Single(await store.ClaimPendingAsync(batchSize: 10));

        Assert.Equal(firstClaim.Id, secondClaim.Id);
        Assert.Equal(firstClaim.OutgoingMessageId, secondClaim.OutgoingMessageId);
        Assert.Equal(2, secondClaim.AttemptCount);

        Assert.True(await store.TryMarkDispatchedAsync(secondClaim.Id, secondClaim.AttemptCount));
        Assert.False(await store.TryMarkFailedAsync(secondClaim.Id, secondClaim.AttemptCount, error));
        Assert.False(await store.TryMarkDispatchedAsync(secondClaim.Id, secondClaim.AttemptCount));
        Assert.Equal(1, await database.QueryScalarAsync<int>($"""
            SELECT COUNT(*) FROM {database.OutboxTableName}
            WHERE Id = @Id AND DispatchedUtc IS NOT NULL AND LastError IS NULL AND ClaimedUtc IS NULL
              AND NextAttemptUtc IS NULL AND QuarantinedUtc IS NULL;
            """, firstClaim.Id));
    }

    [SqlServerFact]
    public async Task Outbox_DueTransportRetryYieldsToWaitingRowAndQuarantinesAtLimit()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options =>
        {
            options.DispatcherBatchSize = 1;
            options.FailedOutboxRetention = TimeSpan.FromHours(1);
            options.OutboxMaxAttempts = 2;
        });
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("transport"),
            new[] { CreateOutboxOperation(), CreateOutboxOperation() });
        await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET CreatedUtc = DATEADD(day, -1, SYSUTCDATETIME());");
        var failing = database.CreateOutboxDispatcher(new FailingOutboxDispatcher());

        Assert.Equal(0, await failing.DispatchPendingAsync());
        var failedId = Assert.Single(await database.QueryStringsAsync($"""
            SELECT OutgoingMessageId FROM {database.OutboxTableName}
            WHERE NextAttemptUtc > SYSUTCDATETIME() AND LastError = 'System.InvalidOperationException';
            """));
        var store = database.CreateOutboxStore();
        Assert.Equal(new SqlCleanupPreview(0, 0, 1, 0, 0), await store.PreviewCleanupAsync());
        Assert.Equal(0, await store.CleanupAsync());
        // Simulate a worker polling after backoff has elapsed, with both operations eligible.
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName}
            SET CreatedUtc = DATEADD(day, -2, SYSUTCDATETIME()), NextAttemptUtc = DATEADD(minute, -1, SYSUTCDATETIME())
            WHERE AttemptCount = 1;
            """);
        var healthy = new RecordingOutboxDispatcher();
        Assert.Equal(1, await database.CreateOutboxDispatcher(healthy).DispatchPendingAsync());
        Assert.NotEqual(failedId, Assert.Single(healthy.DispatchedSnapshot).OutgoingMessageId);

        Assert.Equal(0, await failing.DispatchPendingAsync());
        Assert.Empty(await store.ClaimPendingAsync(10));
        Assert.Equal(new SqlCleanupPreview(0, 0, 0, 1, 0), await store.PreviewCleanupAsync());
        Assert.Equal(0, await store.CleanupAsync());
        Assert.Equal(failedId, Assert.Single(await database.QueryStringsAsync($"""
            SELECT OutgoingMessageId FROM {database.OutboxTableName}
            WHERE AttemptCount = 2 AND LastError = 'System.InvalidOperationException' AND QuarantinedUtc IS NOT NULL
              AND ClaimedUtc IS NULL AND DispatchedUtc IS NULL AND NextAttemptUtc IS NULL;
            """)));
    }

    [SqlServerFact]
    public async Task OutboxStore_RetryDelayDoublesAndStopsGrowing()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options =>
            options.OutboxInitialRetryDelay = TimeSpan.FromSeconds(45));
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("backoff"), new[] { CreateOutboxOperation() });
        var store = database.CreateOutboxStore();

        foreach (var seconds in new[] { 45, 90, 180, 360, 720, 1440, 2880, 2880 })
        {
            var operation = Assert.Single(await store.ClaimPendingAsync(1));
            var claimed = await database.QueryScalarAsync<DateTimeOffset>(
                $"SELECT ClaimedUtc FROM {database.OutboxTableName} WHERE Id = @Id;", operation.Id);
            Assert.True(await store.TryMarkFailedAsync(operation.Id, operation.AttemptCount, new InvalidOperationException("offline")));

            var nextAttempt = await database.QueryScalarAsync<DateTimeOffset>($"""
                SELECT NextAttemptUtc
                FROM {database.OutboxTableName} WHERE Id = @Id AND QuarantinedUtc IS NULL;
                """, operation.Id);
            var now = await database.QueryScalarAsync<DateTimeOffset>("SELECT SYSDATETIMEOFFSET();", operation.Id);
            Assert.InRange(nextAttempt, claimed.AddSeconds(seconds), now.AddSeconds(seconds));
            await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET NextAttemptUtc = SYSUTCDATETIME();");
        }
    }

    [SqlServerFact]
    public async Task Commit_GeneratesDistinctDeterministicOutgoingMessageIds()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var session = await database.CreateSessionAsync();

        await session.CommitAsync(
            database.CreateInboxMessage("message-multiple-outbox"),
            new[]
            {
                CreateOutboxOperation(),
                CreateOutboxOperation()
            });

        var outgoingMessageIds = await database.QueryStringsAsync(
            $"SELECT OutgoingMessageId FROM {database.OutboxTableName} ORDER BY CreatedUtc, Id;");

        Assert.Equal(2, outgoingMessageIds.Count);
        Assert.NotEqual(outgoingMessageIds[0], outgoingMessageIds[1]);
    }

    [SqlServerFact]
    public Task Outbox_LateSuccessCannotCompleteAnotherWorkersClaim()
        => VerifyLateResultAsync(sendFails: false);

    [SqlServerFact]
    public Task Outbox_LateFailureCannotReleaseAnotherWorkersClaim()
        => VerifyLateResultAsync(sendFails: true);

    private async Task VerifyLateResultAsync(bool sendFails)
    {
        await using var database = await _fixture.CreateDatabaseAsync(options => options.OutboxMaxAttempts = 2);
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("overlap"),
            new[] { CreateOutboxOperation(), CreateOutboxOperation() });
        var secondWorker = database.CreateOutboxStore();
        MiniBusOutboxStoredOperation? reclaimed = null;
        var firstWorker = database.CreateOutboxDispatcher(new CallbackOutboxDispatcher(async operation =>
        {
            if (reclaimed is not null)
            {
                return;
            }

            await database.ExecuteNonQueryAsync($"""
                UPDATE {database.OutboxTableName} SET ClaimedUtc = DATEADD(minute, -6, SYSUTCDATETIME())
                WHERE Id = @Id;
                """, new SqlParameter("@Id", operation.Id));
            reclaimed = Assert.Single(await secondWorker.ClaimPendingAsync(1));
            if (sendFails)
            {
                throw new InvalidOperationException("late transport failure");
            }
        }));

        var result = await firstWorker.DispatchPendingBatchAsync();

        Assert.NotNull(reclaimed);
        Assert.Equal(2, reclaimed.AttemptCount);
        Assert.Equal(1, await database.QueryScalarAsync<int>($"""
            SELECT COUNT(*) FROM {database.OutboxTableName}
            WHERE Id = @Id AND AttemptCount = 2 AND ClaimedUtc IS NOT NULL AND DispatchedUtc IS NULL
              AND LastError IS NULL AND NextAttemptUtc IS NULL AND QuarantinedUtc IS NULL;
            """, reclaimed.Id));
        Assert.Empty(await database.CreateOutboxStore().ClaimPendingAsync(1));
        Assert.Equal(new SqlMiniBusOutboxDispatchResult(2, 1, 1), result);
        Assert.Equal(1, await database.CountDispatchedOutboxRowsAsync());
        Assert.True(await secondWorker.TryMarkDispatchedAsync(reclaimed.Id, reclaimed.AttemptCount));
        Assert.Equal(2, await database.CountDispatchedOutboxRowsAsync());
    }

    [SqlServerFact]
    public async Task Outbox_LateDecodeFailurePreservesNewClaim()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("decode"), new[] { CreateOutboxOperation() });
        await database.ExecuteNonQueryAsync($"UPDATE {database.OutboxTableName} SET MessageType = 'unknown.identity';");

        var connections = 0;
        var store = new SqlMiniBusOutboxStore(new MiniBusSqlPersistenceOptions
        {
            SchemaName = database.SchemaName,
            ConnectionFactory = () =>
            {
                // Simulate takeover between reading the bad row and writing its decode failure.
                if (++connections == 2)
                {
                    using var connection = database.CreateConnection();
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = $"""
                        UPDATE {database.OutboxTableName}
                        SET AttemptCount = AttemptCount + 1, ClaimedUtc = SYSUTCDATETIME()
                        WHERE AttemptCount = 1 AND ClaimedUtc IS NOT NULL;
                        """;
                    command.ExecuteNonQuery();
                }
                return database.CreateConnection();
            }
        }, new SqlOutboxOperationSerializer(new JsonMessageSerializer()));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.ClaimPendingAsync(1));

        Assert.Contains("unknown.identity", error.InnerException!.Message, StringComparison.Ordinal);
        Assert.Single(await database.QueryStringsAsync($"""
            SELECT OutgoingMessageId FROM {database.OutboxTableName}
            WHERE AttemptCount = 2 AND ClaimedUtc IS NOT NULL AND LastError IS NULL
              AND NextAttemptUtc IS NULL AND QuarantinedUtc IS NULL;
            """));
    }

    [SqlServerFact]
    public async Task OutboxStore_ReclaimsOperationAfterClaimLeaseExpires()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options =>
        {
            options.OutboxClaimLeaseDuration = TimeSpan.FromSeconds(30);
            options.OutboxMaxAttempts = 1;
        });
        await using var session = await database.CreateSessionAsync();

        await session.CommitAsync(
            database.CreateInboxMessage("message-claim-lease"),
            new[] { CreateOutboxOperation() });

        var store = database.CreateOutboxStore();
        var firstClaim = Assert.Single(await store.ClaimPendingAsync(batchSize: 10));

        Assert.Empty(await store.ClaimPendingAsync(batchSize: 10));

        await database.ExecuteNonQueryAsync(
            $"""
            UPDATE {database.OutboxTableName}
            SET ClaimedUtc = DATEADD(second, -31, SYSUTCDATETIME())
            WHERE Id = @Id;
            """,
            new SqlParameter("@Id", firstClaim.Id));

        var reclaimed = Assert.Single(await store.ClaimPendingAsync(batchSize: 10));
        Assert.Equal(firstClaim.Id, reclaimed.Id);
        Assert.Equal(firstClaim.OutgoingMessageId, reclaimed.OutgoingMessageId);
        Assert.Equal(firstClaim.AttemptCount + 1, reclaimed.AttemptCount);
        Assert.True(await store.TryMarkDispatchedAsync(reclaimed.Id, reclaimed.AttemptCount));
    }

    [SqlServerFact]
    public async Task OutboxStore_ExpiredClaimCanFinishOnceUntilReclaimed()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options => options.OutboxMaxAttempts = 1);
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("expiry"), new[] { CreateOutboxOperation(), CreateOutboxOperation() });
        var store = database.CreateOutboxStore();
        var claims = await store.ClaimPendingAsync(2);
        var success = claims[0];
        var failure = claims[1];
        var error = new InvalidOperationException("transport failed");
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName} SET ClaimedUtc = DATEADD(minute, -6, SYSUTCDATETIME());
            """);

        Assert.True(await store.TryMarkDispatchedAsync(success.Id, success.AttemptCount));
        Assert.True(await store.TryMarkFailedAsync(failure.Id, failure.AttemptCount, error));
        Assert.False(await store.TryMarkDispatchedAsync(failure.Id, failure.AttemptCount));
        Assert.False(await store.TryMarkFailedAsync(failure.Id, failure.AttemptCount, error));
        Assert.Equal(1, await database.QueryScalarAsync<int>($"""
            SELECT COUNT(*) FROM {database.OutboxTableName}
            WHERE Id = @Id AND QuarantinedUtc IS NOT NULL AND DispatchedUtc IS NULL AND ClaimedUtc IS NULL;
            """, failure.Id));

        await database.ExecuteNonQueryAsync($"DELETE FROM {database.OutboxTableName};");
        Assert.False(await store.TryMarkDispatchedAsync(success.Id, success.AttemptCount));
        Assert.False(await store.TryMarkFailedAsync(failure.Id, failure.AttemptCount, error));
    }

    [SqlServerFact]
    public async Task OutboxStore_RedactedFailureStoresOnlyExceptionTypeAndPreservesBackoff()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(database.CreateInboxMessage("redacted"), new[] { CreateOutboxOperation() });
        var store = database.CreateOutboxStore();
        var operation = Assert.Single(await store.ClaimPendingAsync(1));
        var error = new TimeoutException("private", new Exception("inner secret"));

        Assert.True(await store.TryMarkFailedAsync(operation.Id, operation.AttemptCount, error));

        Assert.Equal(typeof(TimeoutException).FullName, Assert.Single(await database.QueryStringsAsync($"""
            SELECT LastError FROM {database.OutboxTableName}
            WHERE ClaimedUtc IS NULL AND AttemptCount = 1 AND NextAttemptUtc > SYSUTCDATETIME();
            """)));
    }

    [SqlServerFact]
    public async Task OutboxStore_RecordsFailedDispatchMetadataAndLeavesOperationRetryable()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await using var session = await database.CreateSessionAsync();

        await session.CommitAsync(
            database.CreateInboxMessage("message-for-failure"),
            new[] { CreateOutboxOperation() });

        var store = database.CreateOutboxStore();
        var operation = Assert.Single(await store.ClaimPendingAsync(batchSize: 10));

        Assert.True(await store.TryMarkFailedAsync(operation.Id, operation.AttemptCount, new InvalidOperationException("transport failed")));

        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT AttemptCount, LastError, ClaimedUtc
            FROM {database.OutboxTableName}
            WHERE Id = @Id;
            """;
        command.Parameters.Add(new SqlParameter("@Id", operation.Id));

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal("System.InvalidOperationException", reader.GetString(1));
        Assert.True(reader.IsDBNull(2));
    }

    [SqlServerFact]
    public async Task HostedOutboxDispatcher_DispatchCycle_DrainsRealSqlOutboxStore()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options =>
        {
            options.DispatcherBatchSize = 1;
        });
        await using var session = await database.CreateSessionAsync();
        await session.CommitAsync(
            database.CreateInboxMessage("message-hosted-dispatch"),
            new[]
            {
                CreateOutboxOperation(),
                CreateOutboxOperation()
            });
        var transportDispatcher = new RecordingOutboxDispatcher();
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IMessageSerializer, JsonMessageSerializer>()
            .AddSingleton<IMiniBusOutboxDispatcher>(transportDispatcher)
            .AddMiniBusSqlPersistence(options =>
            {
                options.SchemaName = database.SchemaName;
                options.ConnectionFactory = database.CreateConnection;
                options.DispatcherBatchSize = 1;
            })
            .AddMiniBusSqlHostedOutboxDispatch(options =>
            {
                options.PollInterval = TimeSpan.FromMilliseconds(10);
                options.MaxBatchesPerCycle = 5;
                options.FailureBackoff = TimeSpan.FromMilliseconds(10);
                options.DrainOnStartup = false;
            })
            .BuildServiceProvider();
        var hostedService = Assert.Single(
            serviceProvider.GetServices<IHostedService>(),
            service => service.GetType() == typeof(SqlMiniBusOutboxHostedDispatcher));

        try
        {
            await hostedService.StartAsync(CancellationToken.None);
            using var waitCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await WaitUntilAsync(
                async () => await database.CountDispatchedOutboxRowsAsync() == 2,
                "SQL hosted outbox dispatcher to dispatch the two pending outbox rows",
                waitCancellation.Token);
        }
        finally
        {
            using var stopCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await hostedService.StopAsync(stopCancellation.Token);
        }

        Assert.Equal(2, transportDispatcher.DispatchedCount);
        Assert.Equal(2, await database.CountDispatchedOutboxRowsAsync());
    }

    [SqlServerFact]
    public async Task Commit_RollsBackInboxRecordWhenOutboxInsertFails()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.DropOutboxTableAsync();

        await using var session = await database.CreateSessionAsync();
        var inboxMessage = database.CreateInboxMessage("message-rollback");

        await Assert.ThrowsAsync<SqlException>(() => session.CommitAsync(
            inboxMessage,
            new[] { CreateOutboxOperation() }));

        await using var verificationSession = await database.CreateSessionAsync();
        Assert.False(await verificationSession.IsProcessedAsync(inboxMessage));
    }

    [SqlServerFact]
    public async Task Cleanup_LeavesOrphanedClaimCheckPayloadAfterProducerRollback()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options =>
            options.DispatchedOutboxRetention = TimeSpan.FromDays(1));
        var payloads = new SqlPersistenceTests.RecordingClaimCheckPayloadStore();
        var writer = new SqlMiniBusOutboxWriter(
            new MiniBusSqlPersistenceOptions { SchemaName = database.SchemaName },
            new SqlOutboxOperationSerializer(new JsonMessageSerializer(),
                new MiniBusClaimCheckOptions { Enabled = true, PayloadThresholdBytes = 1 }, payloads));
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await writer.EnqueueAsync(transaction, "Billing", CreateOutboxOperation());
        var orphan = Assert.Single(payloads.Writes);
        await transaction.RollbackAsync();
        Assert.Equal(0, await database.CountRowsAsync(database.OutboxTableName));

        var store = database.CreateOutboxStore();
        Assert.Equal(new SqlCleanupPreview(0, 0, 0, 0, 0), await store.PreviewCleanupAsync());
        Assert.Equal(0, await store.CleanupAsync());
        Assert.Equal(orphan, Assert.Single(payloads.Writes));
    }

    [SqlServerFact]
    public async Task Cleanup_RetainsDuplicatesUntilLastDispatchIsGone()
    {
        foreach (var retention in new TimeSpan?[] { null, TimeSpan.FromDays(7) })
        {
            await using var db = await _fixture.CreateDatabaseAsync(options =>
            {
                options.InboxRetention = TimeSpan.FromDays(1);
                options.DispatchedOutboxRetention = retention;
                options.CleanupBatchSize = 1;
            });
            async Task CommitAsync()
            {
                await using var session = await db.CreateSessionAsync();
                await session.CommitAsync(db.CreateInboxMessage("repeat"),
                    [CreateOutboxOperation(), CreateOutboxOperation()]);
            }

            Task<string?> OutgoingIdsAsync() => db.QueryScalarAsync<string>($"""
                SELECT STRING_AGG(OutgoingMessageId, ',') WITHIN GROUP (ORDER BY OutgoingMessageId)
                FROM {db.OutboxTableName}
                """);

            await CommitAsync();
            var originalIds = await OutgoingIdsAsync();
            Assert.NotNull(originalIds);
            await db.ExecuteNonQueryAsync($"""
                UPDATE {db.InboxTableName} SET ProcessedUtc = DATEADD(day, -10, SYSUTCDATETIME());
                UPDATE {db.OutboxTableName} SET DispatchedUtc = DATEADD(day, -2, SYSUTCDATETIME());
                """);
            var store = db.CreateOutboxStore();
            Assert.Equal(new SqlCleanupPreview(0, 0, 0, 0, 0), await store.PreviewCleanupAsync());
            Assert.Equal(0, await store.CleanupAsync());
            await using (var duplicate = await db.CreateSessionAsync())
            {
                Assert.False(await duplicate.TryBeginAsync(db.CreateInboxMessage("repeat")));
            }

            if (retention is null) continue;

            await db.ExecuteNonQueryAsync($"UPDATE {db.OutboxTableName} SET DispatchedUtc = DATEADD(day, -9, SYSUTCDATETIME())");
            await db.ExecuteNonQueryAsync($"""
                CREATE TRIGGER [{db.SchemaName}].Interrupt ON {db.OutboxTableName} AFTER DELETE
                AS THROW 51000, 'Interrupted cleanup', 1;
                """);
            Assert.Equal(51000, (await Assert.ThrowsAsync<SqlException>(() => store.CleanupAsync())).Number);
            Assert.Equal(1, await db.CountRowsAsync(db.InboxTableName));
            Assert.Equal(2, await db.CountRowsAsync(db.OutboxTableName));
            await db.ExecuteNonQueryAsync($"DROP TRIGGER [{db.SchemaName}].Interrupt");
            foreach (var remaining in new[] { 1, 0 })
            {
                Assert.Equal(new SqlCleanupPreview(0, 1, 0, 0, 0), await store.PreviewCleanupAsync());
                Assert.Equal(1, await store.CleanupAsync());
                Assert.Equal(remaining, await db.CountRowsAsync(db.OutboxTableName));
                Assert.Equal(1, await db.CountRowsAsync(db.InboxTableName));
            }

            Assert.Equal(1, await store.CleanupAsync());
            Assert.Equal(0, await db.CountRowsAsync(db.InboxTableName));
            await CommitAsync();
            Assert.Equal(2, await db.CountRowsAsync(db.OutboxTableName));
            Assert.Equal(originalIds, await OutgoingIdsAsync());
        }
    }

    [SqlServerFact]
    public async Task Cleanup_PreviewsOneBatchAcrossLargeHistoryAndPreservesCompletedSagas()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options =>
        {
            options.InboxRetention = options.DispatchedOutboxRetention = TimeSpan.FromDays(7);
            options.CleanupBatchSize = 500;
        });
        var sagas = database.CreateSagaPersistence();
        await sagas.CreateAsync(CreateSagaData("completed"));
        var loaded = await sagas.LoadAsync<TestSagaData>("completed");
        await sagas.CompleteAsync(loaded!.Data, loaded.Version);
        await database.ExecuteNonQueryAsync($"""
            DECLARE @old datetimeoffset = DATEADD(day, -30, SYSUTCDATETIME());
            UPDATE {database.SagaTableName} SET CompletedUtc = @old;
            INSERT INTO {database.InboxTableName} (EndpointName, MessageId, ProcessedUtc, HeadersJson)
            SELECT TOP (100000) 'Billing', ROW_NUMBER() OVER (ORDER BY (SELECT NULL)), @old, N'[]'
            FROM sys.all_objects a CROSS JOIN sys.all_objects b;
            INSERT INTO {database.OutboxTableName}
                (Id, OutgoingMessageId, EndpointName, IncomingMessageId, OperationKind, MessageType,
                 Body, HeadersJson, CreatedUtc, DispatchedUtc)
            SELECT NEWID(), MessageId, EndpointName, MessageId, 'Send', 'Invoice', 0x01, HeadersJson, @old, @old
            FROM {database.InboxTableName};
            """);
        var store = database.CreateOutboxStore();
        Assert.Equal(new SqlCleanupPreview(0, 500, 0, 0, 0), await store.PreviewCleanupAsync());
        Assert.Equal(100000, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(100000, await database.CountRowsAsync(database.OutboxTableName));
        Assert.Equal(500, await store.CleanupAsync());
        Assert.Equal(new SqlCleanupPreview(500, 500, 0, 0, 0), await store.PreviewCleanupAsync());
        Assert.Equal(1000, await store.CleanupAsync());
        Assert.Equal(99500, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(99000, await database.CountRowsAsync(database.OutboxTableName));
        Assert.Equal(1, await database.QueryScalarAsync<int>(
            $"SELECT COUNT(*) FROM {database.SagaTableName} WHERE CompletedUtc IS NOT NULL"));
    }

    [SqlServerFact]
    public async Task Cleanup_RechecksSchedulesAndKeepsReplayReservationsDuringOutages()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options =>
        {
            options.InboxRetention = options.DispatchedOutboxRetention = TimeSpan.FromDays(7);
            options.FailedOutboxRetention = TimeSpan.FromDays(1);
        });
        foreach (var id in new[] { "scheduled", "pending", "claimed", "failed", "due" })
        {
            await using var session = await database.CreateSessionAsync();
            await session.CommitAsync(database.CreateInboxMessage(id), new[] { CreateOutboxOperation() });
        }
        await database.ExecuteNonQueryAsync($"""
            DECLARE @old datetimeoffset = DATEADD(day, -30, SYSUTCDATETIME());
            UPDATE {database.InboxTableName} SET ProcessedUtc = @old;
            UPDATE {database.OutboxTableName}
            SET CreatedUtc = @old,
                DispatchedUtc = CASE WHEN IncomingMessageId = 'scheduled' THEN @old END,
                ClaimedUtc = CASE WHEN IncomingMessageId = 'claimed' THEN @old END,
                LastError = CASE WHEN IncomingMessageId IN ('failed', 'due') THEN 'offline' END,
                NextAttemptUtc = CASE WHEN IncomingMessageId = 'due' THEN @old END;
            """);
        var store = database.CreateOutboxStore();
        Assert.Equal(new SqlCleanupPreview(0, 1, 1, 0, 1), await store.PreviewCleanupAsync());
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName} SET DueTime = DATEADD(day, 1, SYSUTCDATETIME())
            WHERE IncomingMessageId = 'scheduled';
            """);
        Assert.Equal(0, await store.CleanupAsync());
        Assert.Equal(5, await database.CountRowsAsync(database.OutboxTableName));
        await using var replay = await database.CreateSessionAsync();
        Assert.True(await replay.IsProcessedAsync(database.CreateInboxMessage("scheduled")));
        Assert.True(await replay.IsProcessedAsync(database.CreateInboxMessage("due")));
    }

    [SqlServerFact]
    public async Task Cleanup_RemovesOnlyExpiredEligibleRowsWithinBatchLimit()
    {
        await using var database = await _fixture.CreateDatabaseAsync(options =>
        {
            options.InboxRetention = TimeSpan.FromDays(7);
            options.DispatchedOutboxRetention = TimeSpan.FromDays(3);
            options.FailedOutboxRetention = null;
            options.CleanupBatchSize = 1;
        });
        await using var oldSession = await database.CreateSessionAsync();
        await oldSession.CommitAsync(
            database.CreateInboxMessage("old-message"),
            new[] { CreateOutboxOperation() });
        await using var freshSession = await database.CreateSessionAsync();
        await freshSession.CommitAsync(
            database.CreateInboxMessage("fresh-message"),
            new[] { CreateOutboxOperation() });

        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.InboxTableName}
            SET ProcessedUtc = DATEADD(day, -10, SYSUTCDATETIME())
            WHERE MessageId = @MessageId;
            """, new SqlParameter("@MessageId", "old-message"));
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName}
            SET DispatchedUtc = DATEADD(day, -4, SYSUTCDATETIME())
            WHERE IncomingMessageId = @MessageId;
            """, new SqlParameter("@MessageId", "old-message"));
        await database.ExecuteNonQueryAsync($"""
            UPDATE {database.OutboxTableName}
            SET LastError = N'failed', CreatedUtc = DATEADD(day, -30, SYSUTCDATETIME())
            WHERE IncomingMessageId = @MessageId;
            """, new SqlParameter("@MessageId", "fresh-message"));

        var store = database.CreateOutboxStore();
        Assert.Equal(new SqlCleanupPreview(0, 1, 0, 0, 0), await store.PreviewCleanupAsync());
        Assert.Equal(1, await store.CleanupAsync());
        Assert.Equal(2, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(new SqlCleanupPreview(1, 0, 0, 0, 0), await store.PreviewCleanupAsync());
        Assert.Equal(1, await store.CleanupAsync());
        Assert.Equal(1, await database.CountRowsAsync(database.InboxTableName));
        Assert.Equal(1, await database.CountRowsAsync(database.OutboxTableName));
        await using var replay = await database.CreateSessionAsync();
        Assert.True(await replay.IsProcessedAsync(database.CreateInboxMessage("fresh-message")));
        Assert.False(await replay.IsProcessedAsync(database.CreateInboxMessage("old-message")));
    }

    [SqlServerFact]
    public async Task SagaPersistence_CreatesLoadsSavesAndCompletesSagaData()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var data = CreateSagaData("saga-lifecycle");

        await persistence.CreateAsync(data);

        var loaded = await persistence.LoadAsync<TestSagaData>("saga-lifecycle");
        Assert.NotNull(loaded);
        Assert.False(string.IsNullOrWhiteSpace(loaded.Version));
        Assert.Equal(data.Id, loaded.Data.Id);
        Assert.Equal("saga-lifecycle", loaded.Data.CorrelationId);
        Assert.Equal("started", loaded.Data.Status);

        loaded.Data.Status = "updated";
        await persistence.SaveAsync(loaded.Data, loaded.Version);

        var saved = await persistence.LoadAsync<TestSagaData>("saga-lifecycle");
        Assert.NotNull(saved);
        Assert.Equal("updated", saved.Data.Status);
        Assert.NotEqual(loaded.Version, saved.Version);

        await persistence.CompleteAsync(saved.Data, saved.Version);

        var completed = await persistence.LoadAsync<TestSagaData>("saga-lifecycle");
        Assert.NotNull(completed);
        Assert.True(completed.Data.IsCompleted);
        Assert.Equal(1, await database.CountRowsAsync(database.SagaTableName));
        Assert.NotNull(await database.QueryScalarAsync<DateTimeOffset?>(
            $"SELECT CompletedUtc FROM {database.SagaTableName} WHERE Id = @Id;",
            data.Id));
    }

    [SqlServerFact]
    public async Task SagaPersistence_CompleteAsyncDoesNotRequireCallerDataToBeMarkedCompleted()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var data = CreateSagaData("saga-complete-column");

        await persistence.CreateAsync(data);

        var loaded = await persistence.LoadAsync<TestSagaData>("saga-complete-column");
        Assert.NotNull(loaded);
        Assert.False(loaded.Data.IsCompleted);

        await persistence.CompleteAsync(loaded.Data, loaded.Version);

        Assert.False(loaded.Data.IsCompleted);
        var completed = await persistence.LoadAsync<TestSagaData>("saga-complete-column");
        Assert.NotNull(completed);
        Assert.True(completed.Data.IsCompleted);
        Assert.NotNull(await database.QueryScalarAsync<DateTimeOffset?>(
            $"SELECT CompletedUtc FROM {database.SagaTableName} WHERE Id = @Id;",
            data.Id));
    }

    [SqlServerFact]
    public async Task SagaPersistence_RejectsCompletionRegression()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var data = CreateSagaData("saga-completion-regression");

        await persistence.CreateAsync(data);

        var loaded = await persistence.LoadAsync<TestSagaData>("saga-completion-regression");
        Assert.NotNull(loaded);

        await persistence.CompleteAsync(loaded.Data, loaded.Version);

        var completed = await persistence.LoadAsync<TestSagaData>("saga-completion-regression");
        Assert.NotNull(completed);
        var completedUtc = await database.QueryScalarAsync<DateTimeOffset?>(
            $"SELECT CompletedUtc FROM {database.SagaTableName} WHERE Id = @Id;",
            data.Id);
        Assert.NotNull(completedUtc);

        completed.Data.IsCompleted = false;

        var exception = await Assert.ThrowsAsync<SagaPersistenceException>(() =>
            persistence.SaveAsync(completed.Data, completed.Version));

        Assert.Contains("cannot be marked incomplete", exception.Message, StringComparison.Ordinal);

        var reloaded = await persistence.LoadAsync<TestSagaData>("saga-completion-regression");
        Assert.NotNull(reloaded);
        Assert.True(reloaded.Data.IsCompleted);
        Assert.Equal(completed.Version, reloaded.Version);
        Assert.Equal(
            completedUtc,
            await database.QueryScalarAsync<DateTimeOffset?>(
                $"SELECT CompletedUtc FROM {database.SagaTableName} WHERE Id = @Id;",
                data.Id));
    }

    [SqlServerFact]
    public async Task SagaPersistence_RejectsDuplicateMissingAndStaleState()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var data = CreateSagaData("saga-concurrency");

        await persistence.CreateAsync(data);

        await Assert.ThrowsAsync<SagaPersistenceException>(() =>
            persistence.CreateAsync(CreateSagaData("saga-concurrency")));

        await Assert.ThrowsAsync<SagaPersistenceException>(() =>
            persistence.SaveAsync(CreateSagaData("missing-saga"), version: "AQIDBAUGBwg="));
        var nullVersion = await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            persistence.SaveAsync(CreateSagaData("saga-concurrency"), version: null!));
        Assert.Equal("version", nullVersion.ParamName);
        var blankVersion = await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            persistence.CompleteAsync(CreateSagaData("saga-concurrency"), version: " "));
        Assert.Equal("version", blankVersion.ParamName);
        var invalidVersion = await Assert.ThrowsAsync<ArgumentException>(() =>
            persistence.SaveAsync(CreateSagaData("saga-concurrency"), version: "not-base64"));
        Assert.Equal("version", invalidVersion.ParamName);
        var wrongLengthVersion = await Assert.ThrowsAsync<ArgumentException>(() =>
            persistence.SaveAsync(CreateSagaData("saga-concurrency"), version: "AQIDBA=="));
        Assert.Equal("version", wrongLengthVersion.ParamName);

        var firstLoad = await persistence.LoadAsync<TestSagaData>("saga-concurrency");
        var secondLoad = await persistence.LoadAsync<TestSagaData>("saga-concurrency");
        Assert.NotNull(firstLoad);
        Assert.NotNull(secondLoad);

        firstLoad.Data.Status = "first";
        await persistence.SaveAsync(firstLoad.Data, firstLoad.Version);

        secondLoad.Data.Status = "second";
        var stale = await Assert.ThrowsAsync<SagaPersistenceException>(() =>
            persistence.SaveAsync(secondLoad.Data, secondLoad.Version));
        Assert.Contains("stale version", stale.Message, StringComparison.Ordinal);
    }

    [SqlServerFact]
    public async Task SagaPersistence_RoundTripsReferenceTypeProperties()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var data = CreateSagaData("saga-serialization");
        data.Details = new TestSagaDetails
        {
            CustomerId = "customer-1",
            Attempts = new List<int> { 1, 2, 3 }
        };

        await persistence.CreateAsync(data);

        var loaded = await persistence.LoadAsync<TestSagaData>("saga-serialization");

        Assert.NotNull(loaded);
        Assert.NotSame(data, loaded.Data);
        Assert.NotNull(loaded.Data.Details);
        Assert.Equal("customer-1", loaded.Data.Details.CustomerId);
        Assert.Equal(new[] { 1, 2, 3 }, loaded.Data.Details.Attempts);
    }

    [SqlServerFact]
    public async Task SagaTimeout_SuccessPersistsSagaStateAndOutboxSchedule()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var registry = new SagaRegistry();
        registry.Register<TimeoutRequestSaga, TestSagaData>();
        var invoker = new SagaInvoker(registry, persistence);
        var dueTime = new DateTimeOffset(2026, 5, 15, 12, 0, 0, TimeSpan.Zero);
        var context = new RecordingMiniBusContext();
        await using var session = await database.CreateSessionAsync();
        var sessionSagaPersistence = Assert.IsAssignableFrom<ISagaPersistence>(session);

        await invoker.InvokeAsync(
            new StartTimeoutSaga("saga-timeout", dueTime),
            context,
            EmptyServiceProvider.Instance,
            persistence: sessionSagaPersistence,
            requireInvocationPersistence: true);

        await session.CommitAsync(
            database.CreateInboxMessage("message-timeout"),
            context.Operations);

        var saga = await persistence.LoadAsync<TestSagaData>("saga-timeout");
        Assert.NotNull(saga);
        Assert.Equal("timeout-requested", saga.Data.Status);
        Assert.Equal(1, await database.CountRowsAsync(database.SagaTableName));

        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT OperationKind, MessageType, HeadersJson, DueTime, CorrelationId
            FROM {database.OutboxTableName};
            """;

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(MiniBusOutboxOperationKind.Schedule.ToString(), reader.GetString(0));
        Assert.Contains(nameof(TestTimeout), reader.GetString(1), StringComparison.Ordinal);
        Assert.Contains("correlation-1", reader.GetString(2), StringComparison.Ordinal);
        Assert.Contains("message-1", reader.GetString(2), StringComparison.Ordinal);
        Assert.Equal(dueTime, reader.GetFieldValue<DateTimeOffset>(3));
        Assert.Equal("correlation-1", reader.GetString(4));
        Assert.False(await reader.ReadAsync());
    }

    [SqlServerFact]
    public async Task SagaProcessing_StartingSagaCanCompleteWithoutBlindUpdate()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var registry = new SagaRegistry();
        registry.Register<CompletingStartingSaga, TestSagaData>();
        var invoker = new SagaInvoker(registry, persistence);
        var context = new RecordingMiniBusContext();
        await using var session = await database.CreateSessionAsync();
        var sessionSagaPersistence = Assert.IsAssignableFrom<ISagaPersistence>(session);

        await invoker.InvokeAsync(
            new StartAndCompleteSaga("saga-start-complete"),
            context,
            EmptyServiceProvider.Instance,
            persistence: sessionSagaPersistence,
            requireInvocationPersistence: true);
        await session.CommitAsync(
            database.CreateInboxMessage("message-saga-start-complete"),
            context.Operations);

        var saga = await persistence.LoadAsync<TestSagaData>("saga-start-complete");
        Assert.NotNull(saga);
        Assert.True(saga.Data.IsCompleted);
        Assert.Equal("completed", saga.Data.Status);
    }

    [SqlServerFact]
    public async Task SagaProcessing_RollsBackCreatedSagaWhenOutboxInsertFails()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var registry = new SagaRegistry();
        registry.Register<TimeoutRequestSaga, TestSagaData>();
        var invoker = new SagaInvoker(registry, persistence);
        var context = new RecordingMiniBusContext();
        await using var session = await database.CreateSessionAsync();
        var sessionSagaPersistence = Assert.IsAssignableFrom<ISagaPersistence>(session);
        var inboxMessage = database.CreateInboxMessage("message-saga-create-rollback");

        await invoker.InvokeAsync(
            new StartTimeoutSaga("saga-create-rollback", DateTimeOffset.UtcNow.AddMinutes(5)),
            context,
            EmptyServiceProvider.Instance,
            persistence: sessionSagaPersistence,
            requireInvocationPersistence: true);
        await database.DropOutboxTableAsync();

        await Assert.ThrowsAsync<SqlException>(() => session.CommitAsync(inboxMessage, context.Operations));

        await using var verificationSession = await database.CreateSessionAsync();
        Assert.False(await verificationSession.IsProcessedAsync(inboxMessage));
        Assert.Null(await persistence.LoadAsync<TestSagaData>("saga-create-rollback"));
    }

    [SqlServerFact]
    public async Task SagaProcessing_RollsBackSavedSagaWhenOutboxInsertFails()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var registry = new SagaRegistry();
        registry.Register<TimeoutRequestSaga, TestSagaData>();
        await persistence.CreateAsync(CreateSagaData("saga-save-rollback"));
        var invoker = new SagaInvoker(registry, persistence);
        var context = new RecordingMiniBusContext();
        await using var session = await database.CreateSessionAsync();
        var sessionSagaPersistence = Assert.IsAssignableFrom<ISagaPersistence>(session);

        await invoker.InvokeAsync(
            new StartTimeoutSaga("saga-save-rollback", DateTimeOffset.UtcNow.AddMinutes(5)),
            context,
            EmptyServiceProvider.Instance,
            persistence: sessionSagaPersistence,
            requireInvocationPersistence: true);
        await database.DropOutboxTableAsync();

        await Assert.ThrowsAsync<SqlException>(() => session.CommitAsync(
            database.CreateInboxMessage("message-saga-save-rollback"),
            context.Operations));

        var saga = await persistence.LoadAsync<TestSagaData>("saga-save-rollback");
        Assert.NotNull(saga);
        Assert.Equal("started", saga.Data.Status);
    }

    [SqlServerFact]
    public async Task SagaProcessing_RollsBackCompletedSagaWhenCommitFails()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        await persistence.CreateAsync(CreateSagaData("saga-complete-rollback"));
        var registry = new SagaRegistry();
        registry.Register<CompletingSaga, TestSagaData>();
        var invoker = new SagaInvoker(registry, persistence);
        var context = new RecordingMiniBusContext();
        await using var session = await database.CreateSessionAsync();
        var sessionSagaPersistence = Assert.IsAssignableFrom<ISagaPersistence>(session);
        var inboxMessage = database.CreateInboxMessage("message-saga-complete-rollback");

        await invoker.InvokeAsync(
            new CompleteSaga("saga-complete-rollback"),
            context,
            EmptyServiceProvider.Instance,
            persistence: sessionSagaPersistence,
            requireInvocationPersistence: true);
        await database.DropOutboxTableAsync();

        await Assert.ThrowsAsync<SqlException>(() => session.CommitAsync(
            inboxMessage,
            new[] { CreateOutboxOperation() }));

        await using var verificationSession = await database.CreateSessionAsync();
        var saga = await persistence.LoadAsync<TestSagaData>("saga-complete-rollback");
        Assert.NotNull(saga);
        Assert.False(saga.Data.IsCompleted);
        Assert.False(await verificationSession.IsProcessedAsync(inboxMessage));
    }

    [SqlServerFact]
    public async Task SagaProcessing_StaleVersionAbortsWithoutCommittingInbox()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        await persistence.CreateAsync(CreateSagaData("saga-stale-abort"));
        var inboxMessage = database.CreateInboxMessage("message-saga-stale-abort");

        {
            await using var session = await database.CreateSessionAsync();
            var sessionSagaPersistence = Assert.IsAssignableFrom<ISagaPersistence>(session);

            Assert.True(await session.TryBeginAsync(inboxMessage));
            var stale = await sessionSagaPersistence.LoadAsync<TestSagaData>("saga-stale-abort");
            Assert.NotNull(stale);
            var current = await persistence.LoadAsync<TestSagaData>("saga-stale-abort");
            Assert.NotNull(current);
            current.Data.Status = "external";
            await persistence.SaveAsync(current.Data, current.Version);
            stale.Data.Status = "stale";

            await Assert.ThrowsAsync<SagaPersistenceException>(() =>
                sessionSagaPersistence.SaveAsync(stale.Data, stale.Version));
        }

        await using var verificationSession = await database.CreateSessionAsync();
        Assert.False(await verificationSession.IsProcessedAsync(inboxMessage));
        var saga = await persistence.LoadAsync<TestSagaData>("saga-stale-abort");
        Assert.NotNull(saga);
        Assert.Equal("external", saga.Data.Status);
    }

    [SqlServerFact]
    public async Task SagaTimeout_FailedSagaDoesNotCommitOutboxSchedule()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var persistence = database.CreateSagaPersistence();
        var registry = new SagaRegistry();
        registry.Register<FailingTimeoutRequestSaga, TestSagaData>();
        var invoker = new SagaInvoker(registry, persistence);
        var context = new RecordingMiniBusContext();

        await Assert.ThrowsAsync<InvalidOperationException>(() => invoker.InvokeAsync(
            new StartTimeoutSaga("saga-timeout-failure", DateTimeOffset.UtcNow.AddMinutes(5)),
            context,
            EmptyServiceProvider.Instance));

        Assert.Single(context.Operations);
        Assert.Equal(0, await database.CountRowsAsync(database.SagaTableName));
        Assert.Equal(0, await database.CountRowsAsync(database.OutboxTableName));
    }

    private static MiniBusOutboxOperation CreateOutboxOperation()
    {
        return new MiniBusOutboxOperation(
            MiniBusOutboxOperationKind.Send,
            new TestCommand(Guid.NewGuid()),
            typeof(TestCommand),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [MiniBusHeaderNames.CorrelationId] = "correlation-1",
                [MiniBusHeaderNames.CausationId] = "message-1"
            },
            DueTime: null);
    }

    private static TestSagaData CreateSagaData(string correlationId)
    {
        return new TestSagaData
        {
            Id = Guid.NewGuid(),
            CorrelationId = correlationId,
            Status = "started"
        };
    }

    private static async Task WaitUntilAsync(
        Func<Task<bool>> condition,
        string description,
        CancellationToken cancellationToken,
        TimeSpan? pollInterval = null)
    {
        var delay = pollInterval ?? TimeSpan.FromMilliseconds(25);

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await condition())
                {
                    return;
                }

                await Task.Delay(delay, cancellationToken);
            }
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"Timed out waiting for {description}.",
                exception);
        }
    }

    private sealed class NullPersistenceSession : IMiniBusPersistenceSession
    {
        public static NullPersistenceSession Instance { get; } = new();

        public Task<bool> TryBeginAsync(MiniBusInboxMessage message, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(false);
        }

        public Task<bool> IsProcessedAsync(MiniBusInboxMessage message, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(false);
        }

        public Task CommitAsync(
            MiniBusInboxMessage message,
            IReadOnlyCollection<MiniBusOutboxOperation> outboxOperations,
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }

    private sealed record ReserveStock(string Sku) : ICommand;

    private sealed record TestEvent : IEvent;

    private sealed record TestCommand(Guid Id) : ICommand;

    private sealed class CallbackOutboxDispatcher(Func<MiniBusOutboxStoredOperation, Task> send) : IMiniBusOutboxDispatcher
    {
        public Task DispatchAsync(MiniBusOutboxStoredOperation operation, CancellationToken cancellationToken = default)
            => send(operation);
    }

    private sealed class FailingOutboxDispatcher : IMiniBusOutboxDispatcher
    {
        public Task DispatchAsync(MiniBusOutboxStoredOperation operation, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("transport unavailable");
        }
    }

    private sealed class RecordingOutboxDispatcher : IMiniBusOutboxDispatcher
    {
        private readonly ConcurrentQueue<MiniBusOutboxStoredOperation> _dispatched = new();

        public int DispatchedCount => _dispatched.Count;

        public IReadOnlyList<MiniBusOutboxStoredOperation> DispatchedSnapshot => _dispatched.ToArray();

        public Task DispatchAsync(
            MiniBusOutboxStoredOperation operation,
            CancellationToken cancellationToken = default)
        {
            _dispatched.Enqueue(operation);
            return Task.CompletedTask;
        }
    }

    private sealed record StartTimeoutSaga(string CorrelationId, DateTimeOffset DueTime) : ICommand;

    private sealed record TestTimeout(string CorrelationId) : ISagaTimeout;

    private sealed record CompleteSaga(string CorrelationId) : ICommand;

    private sealed record StartAndCompleteSaga(string CorrelationId) : ICommand;

    public sealed class TestSagaData : ISagaData
    {
        public Guid Id { get; set; }

        public string CorrelationId { get; set; } = string.Empty;

        public bool IsCompleted { get; set; }

        public string Status { get; set; } = string.Empty;

        public TestSagaDetails? Details { get; set; }
    }

    public sealed class TestSagaDetails
    {
        public string CustomerId { get; set; } = string.Empty;

        public List<int> Attempts { get; set; } = new();
    }

    private sealed class TimeoutRequestSaga :
        MiniBusSaga<TestSagaData>,
        IHandleSagaMessages<StartTimeoutSaga>,
        IHandleSagaMessages<TestTimeout>
    {
        public override void ConfigureHowToFindSaga(SagaMapper<TestSagaData> mapper)
        {
            mapper.StartsWith<StartTimeoutSaga>(message => message.CorrelationId)
                .Correlate<TestTimeout>(message => message.CorrelationId);
        }

        public async Task Handle(StartTimeoutSaga message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Data.Status = "timeout-requested";
            await RequestTimeout(
                    new TestTimeout(message.CorrelationId),
                    message.DueTime,
                    context,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        public Task Handle(TestTimeout message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Data.Status = "timed-out";
            return Task.CompletedTask;
        }
    }

    private sealed class CompletingSaga :
        MiniBusSaga<TestSagaData>,
        IHandleSagaMessages<CompleteSaga>
    {
        public override void ConfigureHowToFindSaga(SagaMapper<TestSagaData> mapper)
        {
            mapper.Correlate<CompleteSaga>(message => message.CorrelationId);
        }

        public Task Handle(CompleteSaga message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Data.Status = "completed";
            MarkAsComplete();
            return Task.CompletedTask;
        }
    }

    private sealed class CompletingStartingSaga :
        MiniBusSaga<TestSagaData>,
        IHandleSagaMessages<StartAndCompleteSaga>
    {
        public override void ConfigureHowToFindSaga(SagaMapper<TestSagaData> mapper)
        {
            mapper.StartsWith<StartAndCompleteSaga>(message => message.CorrelationId);
        }

        public Task Handle(StartAndCompleteSaga message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Data.Status = "completed";
            MarkAsComplete();
            return Task.CompletedTask;
        }
    }

    private sealed class FailingTimeoutRequestSaga :
        MiniBusSaga<TestSagaData>,
        IHandleSagaMessages<StartTimeoutSaga>
    {
        public override void ConfigureHowToFindSaga(SagaMapper<TestSagaData> mapper)
        {
            mapper.StartsWith<StartTimeoutSaga>(message => message.CorrelationId);
        }

        public async Task Handle(StartTimeoutSaga message, MiniBusContext context, CancellationToken cancellationToken)
        {
            await RequestTimeout(
                    new TestTimeout(message.CorrelationId),
                    message.DueTime,
                    context,
                    cancellationToken)
                .ConfigureAwait(false);

            throw new InvalidOperationException("saga failed");
        }
    }

    private sealed class RecordingMiniBusContext : MiniBusContext
    {
        public List<MiniBusOutboxOperation> Operations { get; } = new();

        public override string EndpointName => "Billing";

        public override string MessageId => "message-1";

        public override string CorrelationId => "correlation-1";

        public override string? CausationId => null;

        public override IReadOnlyDictionary<string, string> Headers { get; } = new Dictionary<string, string>
        {
            [MiniBusHeaderNames.CorrelationId] = "correlation-1"
        };

        public override Task Send<TCommand>(TCommand command, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public override Task Publish<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public override Task Schedule<TMessage>(
            TMessage message,
            DateTimeOffset dueTime,
            CancellationToken cancellationToken = default)
        {
            Operations.Add(new MiniBusOutboxOperation(
                MiniBusOutboxOperationKind.Schedule,
                message!,
                typeof(TMessage),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [MiniBusHeaderNames.CorrelationId] = CorrelationId,
                    [MiniBusHeaderNames.CausationId] = MessageId
                },
                dueTime));

            return Task.CompletedTask;
        }
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public static EmptyServiceProvider Instance { get; } = new();

        public object? GetService(Type serviceType)
        {
            return null;
        }
    }

    public sealed class SqlServerFixture : IAsyncLifetime
    {
        private readonly string? _externalConnectionString;
        private MsSqlContainer? _container;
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
                _container = new MsSqlBuilder()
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

        internal async Task<SqlServerTestDatabase> CreateDatabaseAsync(
            Action<MiniBusSqlPersistenceOptions>? configureOptions = null, string? schema005Collation = null)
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
                    $"Set {ConnectionStringEnvironmentVariable} or enable Docker to run SQL Server-backed MiniBus persistence tests.");
            }

            var database = new SqlServerTestDatabase(
                connectionString,
                $"MiniBusTest_{Guid.NewGuid():N}",
                configureOptions);
            await database.ApplySchemaAsync(schema005Collation);
            return database;
        }
    }

    internal sealed class SqlServerTestDatabase : IAsyncDisposable
    {
        private readonly MiniBusSqlPersistenceOptions _options;
        private readonly SqlOutboxOperationSerializer _operationSerializer;
        private readonly SqlSagaDataSerializer _sagaDataSerializer;

        internal SqlServerTestDatabase(
            string connectionString,
            string schemaName,
            Action<MiniBusSqlPersistenceOptions>? configureOptions)
        {
            ConnectionString = connectionString;
            SchemaName = schemaName;
            InboxTableName = $"[{SchemaName}].[Inbox]";
            OutboxTableName = $"[{SchemaName}].[Outbox]";
            SagaTableName = $"[{SchemaName}].[Sagas]";
            BusinessTableName = $"[{SchemaName}].[BusinessData]";
            _options = new MiniBusSqlPersistenceOptions
            {
                SchemaName = SchemaName,
                ConnectionFactory = CreateConnection
            };
            configureOptions?.Invoke(_options);
            _operationSerializer = new SqlOutboxOperationSerializer(new JsonMessageSerializer());
            _sagaDataSerializer = new SqlSagaDataSerializer(new JsonMessageSerializer());
        }

        public string ConnectionString { get; }

        public string SchemaName { get; }

        public string InboxTableName { get; }

        public string OutboxTableName { get; }

        public string SagaTableName { get; }

        public string BusinessTableName { get; }

        public SqlConnection CreateConnection()
        {
            return new SqlConnection(ConnectionString);
        }

        public async ValueTask<IMiniBusPersistenceSession> CreateSessionAsync()
        {
            return await CreateSessionFactory().CreateAsync();
        }

        public SqlMiniBusPersistenceSessionFactory CreateSessionFactory()
        {
            return new SqlMiniBusPersistenceSessionFactory(
                _options,
                _operationSerializer,
                _sagaDataSerializer,
                new NoopSqlMiniBusOutboxDispatchSignal());
        }

        public SqlMiniBusOutboxWriter CreateWriter() => new(_options, _operationSerializer);

        public ISqlMiniBusOutboxStore CreateOutboxStore()
        {
            return new SqlMiniBusOutboxStore(_options, _operationSerializer);
        }

        public SqlMiniBusOutboxDispatcher CreateOutboxDispatcher(IMiniBusOutboxDispatcher dispatcher)
        {
            return new SqlMiniBusOutboxDispatcher(
                CreateOutboxStore(),
                dispatcher,
                _options);
        }

        public ISagaPersistence CreateSagaPersistence()
        {
            return new SqlSagaPersistence(
                _options,
                _sagaDataSerializer);
        }

        public MiniBusInboxMessage CreateInboxMessage(string messageId)
        {
            return new MiniBusInboxMessage(
                "Billing",
                messageId,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [MiniBusHeaderNames.CorrelationId] = "correlation-1"
                },
                DateTimeOffset.UtcNow);
        }

        public async Task<bool> ObjectExistsAsync(string tableName)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT OBJECT_ID(@ObjectName, N'U');";
            command.Parameters.Add(new SqlParameter("@ObjectName", $"{SchemaName}.{tableName}"));

            return await command.ExecuteScalarAsync() is not DBNull and not null;
        }

        public async Task<T?> QueryScalarAsync<T>(string commandText, Guid? id = null)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = commandText;
            if (id.HasValue)
            {
                command.Parameters.Add(new SqlParameter("@Id", id.Value));
            }

            var value = await command.ExecuteScalarAsync();

            if (value is null or DBNull)
            {
                return default;
            }

            return (T)value;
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

        public async Task<int> CountRowsAsync(string tableName)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }

        public async Task<int> CountDispatchedOutboxRowsAsync()
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT COUNT(*)
                FROM {OutboxTableName}
                WHERE DispatchedUtc IS NOT NULL;
                """;
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }

        public async Task CreateBusinessTableAsync()
        {
            await ExecuteNonQueryAsync($"""
                CREATE TABLE {BusinessTableName}
                (
                    Id int NOT NULL CONSTRAINT PK_{SchemaName}_BusinessData PRIMARY KEY
                );
                """);
        }

        public async Task InsertBusinessRecordAsync(
            DbConnection connection,
            DbTransaction transaction,
            int id)
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO {BusinessTableName} (Id) VALUES (@Id);";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@Id";
            parameter.Value = id;
            command.Parameters.Add(parameter);
            await command.ExecuteNonQueryAsync();
        }

        public async Task DropOutboxTableAsync()
        {
            await ExecuteNonQueryAsync($"DROP TABLE {OutboxTableName};");
        }

        public async ValueTask DisposeAsync()
        {
            await ExecuteNonQueryAsync($"""
                DROP PROCEDURE IF EXISTS [{SchemaName}].RecoverOutbox;
                DROP TABLE IF EXISTS [{SchemaName}].OtherOutbox;
                DROP TABLE IF EXISTS [{SchemaName}].ProducerKeys;
                DROP TABLE IF EXISTS [{SchemaName}].OutboxRecovery;

                IF OBJECT_ID(N'{SchemaName}.BusinessData', N'U') IS NOT NULL
                    DROP TABLE {BusinessTableName};

                IF OBJECT_ID(N'{SchemaName}.Outbox', N'U') IS NOT NULL
                    DROP TABLE {OutboxTableName};

                IF OBJECT_ID(N'{SchemaName}.Sagas', N'U') IS NOT NULL
                    DROP TABLE {SagaTableName};

                IF OBJECT_ID(N'{SchemaName}.Inbox', N'U') IS NOT NULL
                    DROP TABLE {InboxTableName};

                IF SCHEMA_ID(N'{SchemaName}') IS NOT NULL
                    EXEC(N'DROP SCHEMA [{SchemaName}]');
                """);
        }

        public async Task InstallRecoveryAsync()
        {
            var path = Path.GetFullPath("../../../../../docs/recover-outbox.sql", AppContext.BaseDirectory);
            var script = File.ReadAllText(path).ReplaceLineEndings("\n").Replace("MiniBus.", $"{SchemaName}.", StringComparison.Ordinal);
            foreach (var batch in script.Split("\nGO\n"))
            {
                await ExecuteNonQueryAsync(batch);
            }
        }

        public async Task ApplySchemaAsync(string? schema005Collation = null)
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
                if (schema005Collation is not null && string.CompareOrdinal(Path.GetFileName(scriptPath)[..3], "005") > 0)
                {
                    continue;
                }

                var script = File.ReadAllText(scriptPath);
                script = script
                    .Replace("SCHEMA_ID(N'MiniBus')", $"SCHEMA_ID(N'{SchemaName}')", StringComparison.Ordinal)
                    .Replace("CREATE SCHEMA MiniBus", $"CREATE SCHEMA [{SchemaName}]", StringComparison.Ordinal)
                    .Replace("OBJECT_ID(N'MiniBus.Outbox'", $"OBJECT_ID(N'{SchemaName}.Outbox'", StringComparison.Ordinal)
                    .Replace("OBJECT_ID(N'MiniBus.Inbox'", $"OBJECT_ID(N'{SchemaName}.Inbox'", StringComparison.Ordinal)
                    .Replace("N'MiniBus.Outbox'", $"N'{SchemaName}.Outbox'", StringComparison.Ordinal)
                    .Replace("N'MiniBus'", $"N'{SchemaName}'", StringComparison.Ordinal)
                    .Replace("MiniBus.", $"{SchemaName}.", StringComparison.Ordinal);

                if (schema005Collation is not null)
                {
                    script = script.Replace("nvarchar(200) NOT NULL", $"nvarchar(200) COLLATE {schema005Collation} NOT NULL")
                        .Replace("nvarchar(1024) NOT NULL", $"nvarchar(1024) COLLATE {schema005Collation} NOT NULL");
                }
                await ExecuteNonQueryAsync(script);
            }
        }

        private static bool IsVersionedSchemaScriptName(string? fileName)
        {
            return fileName is { Length: > 4 }
                   && char.IsDigit(fileName[0])
                   && char.IsDigit(fileName[1])
                   && char.IsDigit(fileName[2])
                   && fileName[3] == '-';
        }

        public async Task ExecuteNonQueryAsync(string commandText, params SqlParameter[] parameters)
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = commandText;
            command.Parameters.AddRange(parameters);
            await command.ExecuteNonQueryAsync();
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
                using var pipe = new NamedPipeClientStream(
                    ".",
                    "docker_engine",
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous);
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
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                var connectTask = socket.ConnectAsync(new UnixDomainSocketEndPoint(path));
                return connectTask.Wait(TimeSpan.FromMilliseconds(250)) && socket.Connected;
            }
            catch
            {
                return false;
            }
        }
    }

    private sealed class JsonMessageSerializer : IMessageSerializer
    {
        public BinaryData Serialize(object message, Type messageType)
        {
            return new BinaryData(JsonSerializer.SerializeToUtf8Bytes(message, messageType));
        }

        public object Deserialize(BinaryData body, Type messageType)
        {
            using var stream = body.ToStream();
            return JsonSerializer.Deserialize(stream, messageType)
                   ?? throw new InvalidOperationException($"Failed to deserialize body as {messageType.FullName}.");
        }
    }
}
