using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Builder;
using MiniBus.Tooling.Web;
using MiniBus.Tooling.Web.Tests;
using Microsoft.Data.SqlClient;
using MiniBus.Core.Persistence;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;
using System.Text.Json;
using MiniBus.Tooling.Cli;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;
using Xunit;

namespace MiniBus.Tooling.Sql.Tests;

public sealed class SqlMiniBusToolingReaderIntegrationTests :
    IClassFixture<SqlServerFixture>
{
    private readonly SqlServerFixture _fixture;

    public SqlMiniBusToolingReaderIntegrationTests(SqlServerFixture fixture)
    {
        _fixture = fixture;
    }

    [SqlServerFact]
    public async Task ExactKeys_PagesAndTimelinesSeparateSimilarIds()
    {
        foreach (var collation in new[] { "Latin1_General_100_CI_AI", "Latin1_General_100_CS_AS" })
        {
            await using var db = await _fixture.CreateDatabaseAsync(collation);
            string[] ids = ["Cafe", "cafe", "Café", "Cafe "];
            // The outgoing ID index uses the column collation, so give each variant a unique prefix.
            string OutgoingId(string suffix, string id) => suffix + Array.IndexOf(ids, id) + id;

            await db.InsertInboxRawHeadersAsync("Invalid", "broken", "{");
            foreach (var id in ids)
            {
                await db.InsertInboxRawHeadersAsync("Billing", "in-" + id, """{"MiniBus.CorrelationId":"other"}""", id);
                await db.InsertInboxRawHeadersAsync("Legacy", "in-" + id,
                    JsonSerializer.Serialize(new Dictionary<string, string> { ["MiniBus.CorrelationId"] = id }));
                foreach (var suffix in new[] { "a", "b" })
                {
                    await db.InsertInboxAsync(id, suffix, "unrelated");
                    await db.InsertOutboxAsync(id, "in-" + id, OutgoingId(suffix, id), "Send", "Invoice", id, null, null);
                    await db.InsertSagaAsync(suffix, id, false);
                }
            }

            var reader = db.CreateReader();
            IMiniBusOutboxToolingReader outbox = reader;
            IMiniBusSagaToolingReader sagas = reader;
            Assert.Empty((await reader.ListAsync(new MiniBusToolingQueryFilter { CorrelationId = "other" })).Records);
            foreach (var id in ids)
            {
                var message = new MiniBusToolingQueryFilter { MessageId = "in-" + id, Limit = 1 };
                var correlation = new MiniBusToolingQueryFilter { CorrelationId = id, Limit = 1 };
                foreach (var filter in new[] { message, correlation })
                {
                    await CheckPages("in-" + id, filter, f => reader.ListAsync(f), row => row.MessageId, row => row.EndpointName);
                    await CheckPages("in-" + id, filter, f => outbox.ListAsync(f), row => row.IncomingMessageId, row => row.OutgoingMessageId);
                }
                await CheckPages(id, correlation, f => sagas.ListAsync(f), row => row.CorrelationId, row => row.DataType);
                var endpoint = new MiniBusToolingQueryFilter { EndpointName = id, Limit = 1 };
                await CheckPages(id, endpoint, f => reader.ListAsync(f), row => row.EndpointName, row => row.MessageId);
                await CheckPages(id, endpoint, f => outbox.ListAsync(f), row => row.EndpointName, row => row.OutgoingMessageId);
                var outgoingId = OutgoingId("a", id);
                var outgoing = await outbox.ListAsync(message with { MessageId = outgoingId });
                foreach (var neighbor in ids.Where(other => other != id))
                {
                    var nearMiss = outgoingId[..^id.Length] + neighbor;
                    Assert.Empty((await outbox.ListAsync(message with { MessageId = nearMiss })).Records);
                }
                Assert.Equal(outgoingId, Assert.Single(outgoing.Records).OutgoingMessageId);
                Assert.False(outgoing.IsTruncated);

                foreach (var query in new[] { new MiniBusTimelineQuery { MessageId = "in-" + id }, new MiniBusTimelineQuery { CorrelationId = id } })
                {
                    var timeline = await reader.ReadAsync(query);
                    Assert.Equal(6, timeline.Fragments.Count);
                    Assert.All(timeline.Fragments, fragment => Assert.Equal(id, fragment.Details["correlationId"]));
                }

                async Task CheckPages<T>(string expected, MiniBusToolingQueryFilter filter,
                    Func<MiniBusToolingQueryFilter, Task<MiniBusToolingQueryResult<T>>> read,
                    Func<T, string> identity, Func<T, string> distinctKey)
                {
                    var first = await read(filter);
                    Assert.NotNull(first.NextCursor);
                    var last = await read(filter with { Cursor = first.NextCursor });
                    Assert.Null(last.NextCursor);
                    var one = Assert.Single(first.Records);
                    var two = Assert.Single(last.Records);
                    Assert.Equal(expected, identity(one));
                    Assert.Equal(expected, identity(two));
                    Assert.NotEqual(distinctKey(one), distinctKey(two));
                }
            }
        }
    }

    [SqlServerFact]
    public async Task SagaDiagnosis_ReportsStallMessagesAndSubsequentCompletion()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await db.InsertSagaAsync("Billing", "flow", false, DateTimeOffset.UtcNow.AddHours(-2));
        await db.InsertSagaAsync("Other", "flow", false);
        await db.InsertInboxAsync("Billing", "private-in", "flow");
        await db.InsertOutboxAsync("Billing", "private-in", "private-out", "Send", "Invoice", "flow", null, null);
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, """
                {"expectations":[{"dataType":"Billing","maxAgeMinutes":180,"maxIdleMinutes":30}]}
                """);

            async Task<JsonElement> Diagnose()
            {
                var output = new StringWriter();
                var error = new StringWriter();
                var code = await MiniBusToolingCliProgram.RunAsync(
                    ["sagas", "diagnose", "--schema", db.SchemaName, "--correlation-id", "flow", "--input", path],
                    output, error, getSetting: key => key == "MINIBUS_TOOLING_SQL_CONNECTION_STRING" ? db.ConnectionString : null);
                Assert.True(code == 0, error.ToString());
                Assert.DoesNotContain("private-", output.ToString());
                return JsonSerializer.Deserialize<JsonElement>(output.ToString());
            }

            var stalled = await Diagnose();
            var rows = stalled.GetProperty("sagas").EnumerateArray().ToArray();
            Assert.Equal("unknown", rows.Single(r => r.GetProperty("dataType").GetString() == "Other").GetProperty("assessment").GetString());
            var billing = rows.Single(r => r.GetProperty("dataType").GetString() == "Billing");
            Assert.Equal("overdue", billing.GetProperty("assessment").GetString());
            Assert.True(billing.GetProperty("idleExceeded").GetBoolean());
            Assert.False(billing.GetProperty("ageExceeded").GetBoolean());
            Assert.Equal(["Inbox", "Outbox"], stalled.GetProperty("messages").EnumerateArray()
                .Select(m => m.GetProperty("source").GetString()).Order());
            Assert.Contains("No matching application observations.", stalled.GetProperty("gaps").ToString());

            await db.ExecuteNonQueryAsync($"""
                UPDATE [{db.SchemaName}].Sagas SET IsCompleted = 1, CompletedUtc = SYSUTCDATETIME(),
                    UpdatedUtc = SYSUTCDATETIME() WHERE DataType = 'Billing'
                """);
            var recovered = await Diagnose();
            var completed = recovered.GetProperty("sagas").EnumerateArray()
                .Single(r => r.GetProperty("dataType").GetString() == "Billing");
            Assert.Equal("completed", completed.GetProperty("assessment").GetString());
            Assert.Equal(JsonValueKind.Null, completed.GetProperty("idleExceeded").ValueKind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SqlServerFact]
    public async Task ExactKeys_InboxCursorVisitsEachPaddedKeyOnce()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        var time = DateTimeOffset.UtcNow;
        var expected = new[] { ("Billing ", "hold"), ("Billing", "hold "), ("Billing", "hold") };
        foreach (var (endpoint, message) in expected)
        {
            await db.InsertInboxAsync(endpoint, message, "order", time);
        }

        var reader = db.CreateReader();
        var filter = new MiniBusToolingQueryFilter { Limit = 1 };
        foreach (var pair in expected)
        {
            var page = await reader.ListAsync(filter);
            var row = Assert.Single(page.Records);
            Assert.Equal(pair, (row.EndpointName, row.MessageId));
            Assert.Equal(pair != expected[^1], page.NextCursor is not null);
            filter = filter with { Cursor = page.NextCursor };
        }
    }

    [SqlServerFact]
    public async Task Lists_SeekPastTiesAndReapplyFilters()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        var time = DateTimeOffset.UtcNow;
        foreach (var id in new[] { "a", "b", "c" })
        {
            await db.InsertInboxAsync("Billing", id, "order", processedUtc: time);
            await db.InsertOutboxAsync("Billing", "in", id, "Send", id == "b" ? "Other" : "Invoice",
                "order", null, null, time);
            await db.InsertSagaAsync("Saga", id, false, time);
        }

        await db.InsertInboxAsync("billing", "d", "order", processedUtc: time);
        var reader = db.CreateReader();
        var filter = new MiniBusToolingQueryFilter { Limit = 2, EndpointName = "Billing" };
        var first = await reader.ListAsync(filter);
        Assert.Equal(["c", "b"], first.Records.Select(row => row.MessageId));
        Assert.True(first.IsTruncated);
        await db.InsertInboxAsync("Billing", "new", "order", processedUtc: time.AddDays(1));
        var last = await reader.ListAsync(filter with { Cursor = first.NextCursor });
        Assert.Equal("a", Assert.Single(last.Records).MessageId);
        Assert.False(last.IsTruncated);
        Assert.False((await reader.ListAsync(filter with { Cursor = "invalid!" })).IsSupported);

        IMiniBusOutboxToolingReader outbox = reader;
        var invoices = filter with { MessageType = "Invoice", Limit = 1 };
        Assert.False((await outbox.ListAsync(invoices with { Cursor = first.NextCursor })).IsSupported);
        var one = await outbox.ListAsync(invoices);
        Assert.True(one.IsTruncated);
        var two = await outbox.ListAsync(invoices with { Cursor = one.NextCursor });
        Assert.False(two.IsTruncated);
        Assert.Equal(["a", "c"], one.Records.Concat(two.Records).Select(row => row.OutgoingMessageId).Order());

        IMiniBusSagaToolingReader sagas = reader;
        var all = new MiniBusToolingQueryFilter { Limit = 2 };
        var start = await sagas.ListAsync(all);
        Assert.True(start.IsTruncated);
        var end = await sagas.ListAsync(all with { Cursor = start.NextCursor });
        Assert.False(end.IsTruncated);
        Assert.Equal(3, start.Records.Concat(end.Records).DistinctBy(row => row.Id).Count());
    }

    [SqlServerFact]
    public async Task Doctor_DetectsSchemaDriftAndOnlyUndispatchedOrphans()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        Task<IReadOnlyList<DeploymentCheck>> Inspect() =>
            SqlDeploymentInspector.ReadAsync(db.ConnectionString, db.SchemaName, ["Billing"]);

        await db.InsertOutboxAsync("Old", "in", "sent", "Send", "Invoice", "order", DateTimeOffset.UtcNow, null);
        await db.InsertOutboxAsync("Billing", "in", "new", "Send", "Invoice", "order", null, null);
        var healthy = await Inspect();
        Assert.Equal(4, healthy.Count);
        Assert.All(healthy, c => Assert.Equal("pass", c.Status));

        await db.InsertOutboxAsync("Billing ", "in", "space", "Send", "Invoice", "order", null, null);
        Assert.Equal("sql.orphans", Assert.Single(await Inspect(), c => c.Status == "fail").Check);
        await db.InsertOutboxAsync("billing", "in", "case", "Send", "Invoice", "order", null, null);
        Assert.Contains("2 undeclared", Assert.Single(await Inspect(), c => c.Status == "fail").Detail);
        await db.ExecuteNonQueryAsync($"""
            ALTER TABLE [{db.SchemaName}].Outbox DROP COLUMN NextAttemptUtc;
            ALTER INDEX IX_MiniBus_Outbox_Pending ON [{db.SchemaName}].Outbox DISABLE;
            """);
        var drift = await Inspect();
        Assert.Contains(drift, c => c.Check == "sql.columns" && c.Detail.Contains("NextAttemptUtc"));
        Assert.Contains(drift, c => c.Check == "sql.indexes" && c.Detail.Contains("ClaimedUtc"));
    }

    [SqlServerFact]
    public async Task Health_GroupsExactEndpointsAndCountsOnlyIdleActiveSagas()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var reader = database.CreateReader();
        var empty = await reader.ReadHealthAsync();
        Assert.Empty(empty.Endpoints);
        Assert.Equal(0, empty.OverdueSagas);

        var old = DateTimeOffset.UtcNow.AddDays(-2);
        await database.InsertSagaAsync("Saga", "idle", false, old);
        await database.InsertSagaAsync("Saga", "done", true, old);
        await database.InsertSagaAsync("Saga", "recent", false);
        await database.InsertOutboxAsync("Billing", "in", "sent", "Send", "Invoice", "order", old, null);
        await database.InsertOutboxAsync("Billing", "in", "retry", "Send", "Invoice", "order",
            null, "private", old, null, old);
        await database.InsertOutboxAsync("Billing", "in", "held", "Send", "Invoice", "order",
            null, "private", old, null, old, old);
        await database.InsertOutboxAsync("billing", "in", "new", "Send", "Invoice", "order", null, null);

        var result = await reader.ReadHealthAsync();
        Assert.Equal(1, result.OverdueSagas);
        Assert.Equal("idle", result.OverdueCorrelationId);
        Assert.Null(result.IntervalSeconds);
        Assert.Collection(result.Endpoints,
            row =>
            {
                Assert.Equal(new DispatchHealth("Billing", 1, old, 1, "retry", 1, "held")
                {
                    BacklogMessageId = "retry", ExpiredClaims = 0,
                    OldestEligibleSeconds = (result.ObservedUtc - old).TotalSeconds
                }, row);
            },
            row => Assert.Equal(new DispatchHealth("billing", 1, null, 0, null, 0, null)
            {
                BacklogMessageId = "new", ExpiredClaims = 0,
                OldestEligibleSeconds = row.OldestEligibleSeconds
            }, row));
    }

    [SqlServerFact]
    public async Task Health_AccountsForLeasesBackoffAndRetainedInterval()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var now = DateTimeOffset.UtcNow;
        var past = now.AddMinutes(-2);
        var future = now.AddMinutes(2);
        Task Seed(string id, DateTimeOffset? claim = null, DateTimeOffset? retry = null,
            DateTimeOffset? sent = null, DateTimeOffset? held = null) =>
            database.InsertOutboxAsync("A", "input", id, "Send", "Invoice", "order", sent, null,
                past.AddHours(-1), claim, retry, held);

        await Seed("expired", past, past.AddSeconds(10));
        await Seed("leased", now);
        await Seed("waiting", retry: future);
        await Seed("held", past, held: now);
        await Seed("boundary", past, sent: past);
        await Seed("sent", sent: now);
        await Seed("future", sent: future);
        var unknown = Assert.Single((await database.CreateReader().ReadHealthAsync()).Endpoints);
        Assert.Null(unknown.ExpiredClaims);
        Assert.Null(unknown.OldestEligibleSeconds);
        Assert.Null(unknown.IntervalDispatches);

        var reader = new SqlMiniBusToolingReader(new MiniBusSqlToolingOptions
        {
            ConnectionString = database.ConnectionString, SchemaName = database.SchemaName,
            OutboxClaimLeaseSeconds = 60
        });
        var snapshot = await reader.ReadHealthAsync(past, default);
        Assert.Equal((snapshot.ObservedUtc - past).TotalSeconds, snapshot.IntervalSeconds);
        var row = Assert.Single(snapshot.Endpoints);
        Assert.Equal(3, row.Backlog);
        Assert.Equal(2, row.Retries);
        Assert.Equal(1, row.Quarantined);
        Assert.Equal(1, row.ExpiredClaims);
        Assert.Equal("expired", row.ExpiredMessageId);
        Assert.Equal((snapshot.ObservedUtc - past.AddSeconds(60)).TotalSeconds, row.OldestEligibleSeconds);
        Assert.Equal(1, row.IntervalDispatches);
        foreach (var invalid in new[] { future, past.AddHours(-1), DateTimeOffset.UtcNow })
        {
            var gap = await reader.ReadHealthAsync(invalid, default);
            Assert.Null(gap.IntervalSeconds);
            Assert.Null(Assert.Single(gap.Endpoints).IntervalDispatches);
        }
    }

    [SqlServerFact]
    public async Task Health_ShowsStallThenDrainAcrossDispatcherRestart()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var options = new MiniBusSqlPersistenceOptions
        {
            ConnectionFactory = () => new SqlConnection(database.ConnectionString),
            SchemaName = database.SchemaName
        };
        var transport = new RecordingTransport();
        SqlMiniBusOutboxDispatcher Start() => new(
            new SqlMiniBusOutboxStore(options, new SqlOutboxOperationSerializer(new SystemTextJsonMessageSerializer())),
            transport, options);
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "true";
        builder.Configuration["MiniBus:Tooling:Sql:ConnectionString"] = database.ConnectionString;
        builder.Configuration["MiniBus:Tooling:Sql:SchemaName"] = database.SchemaName;
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        await using var app = builder.Build();
        app.MapMiniBusToolingWebApi();

        async Task<SqlHealth> Observe(DateTimeOffset? since = null)
        {
            var query = since.HasValue ? "?since=" + Uri.EscapeDataString(since.Value.ToString("O")) : "";
            var result = await LocalToolingRequest.GetAsync(app, query, path: "/api/tooling/health");
            Assert.Equal(200, result.Status);
            var health = JsonSerializer.Deserialize<MiniBusHealth>(result.Body, JsonSerializerOptions.Web);
            return Assert.IsType<SqlHealth>(health?.Sql);
        }

        // Stop the polling loop between batches, then enqueue work while it is stopped.
        var firstPoll = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task PollAsync(CancellationToken token)
        {
            var dispatcher = Start();
            while (true)
            {
                firstPoll.TrySetResult(await dispatcher.DispatchPendingAsync(token));
                await Task.Delay(TimeSpan.FromSeconds(10), token);
            }
        }

        using var stopped = new CancellationTokenSource();
        var polling = PollAsync(stopped.Token);
        await Task.WhenAny(firstPoll.Task, polling);
        if (polling.IsCompleted) await polling;
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => polling);
        Assert.Equal(0, await firstPoll.Task);
        await database.InsertOutboxAsync("Billing", "input", "pending", "Send",
            typeof(TestMessage).AssemblyQualifiedName!, "order", null, null);
        var first = await Observe();
        Assert.Equal(1, Assert.Single(first.Endpoints).Backlog);
        await Task.Delay(1100);
        var stalled = await Observe(first.ObservedUtc);
        var pending = Assert.Single(stalled.Endpoints);
        Assert.Equal(1, pending.Backlog);
        Assert.True(pending.OldestEligibleSeconds >= stalled.IntervalSeconds);
        Assert.Equal(0, pending.IntervalDispatches);
        Assert.Equal(0, transport.Sends);

        Assert.Equal(1, await Start().DispatchPendingAsync());
        await Task.Delay(1100);
        var drained = Assert.Single((await Observe(stalled.ObservedUtc)).Endpoints);
        Assert.Equal(0, drained.Backlog);
        Assert.Null(drained.OldestEligibleSeconds);
        Assert.Equal(1, drained.IntervalDispatches);
        Assert.NotNull(drained.LastDispatchUtc);
        Assert.Equal(1, transport.Sends);
    }

    private sealed record TestMessage : MiniBus.Core.Contracts.IMessage;

    private sealed class RecordingTransport : IMiniBusOutboxDispatcher
    {
        public int Sends { get; private set; }

        public Task DispatchAsync(MiniBusOutboxStoredOperation operation, CancellationToken cancellationToken = default)
        {
            Sends++;
            return Task.CompletedTask;
        }
    }

    [SqlServerFact]
    public async Task Outbox_RecoveryFiltersMatchRowsBeforeLimitAndRespectLease()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var now = DateTimeOffset.UtcNow;
        var past = now.AddHours(-2);
        var future = now.AddHours(2);
        async Task Seed(string id, DateTimeOffset? claim = null, DateTimeOffset? retry = null,
            DateTimeOffset? quarantine = null, DateTimeOffset? dispatched = null, string? error = null)
        {
            await database.InsertOutboxAsync("Billing", "incoming", id, "Send", "Invoice", "order",
                dispatched, error, now, claim, retry, quarantine);
        }

        await Seed("RetryScheduled", retry: future, error: "secret");
        await Seed("RetryDue", retry: past, error: "secret");
        await Seed("Quarantined", quarantine: past, error: "secret");
        await Seed("ExpiredClaim", claim: past, retry: past);
        await Seed("Claimed", claim: now, retry: past);
        await Seed("Dispatched", dispatched: past);
        await Seed("Pending");
        await Seed("Failed", error: "legacy secret");

        IMiniBusOutboxToolingReader reader = new SqlMiniBusToolingReader(new MiniBusSqlToolingOptions
        {
            ConnectionString = database.ConnectionString,
            SchemaName = database.SchemaName,
            OutboxClaimLeaseSeconds = 3600
        });
        var rows = (await reader.ListAsync(new MiniBusToolingQueryFilter())).Records;
        Assert.Equal(8, rows.Count);
        foreach (var status in Enum.GetNames<MiniBusOutboxStatus>())
        {
            var result = await reader.ListAsync(new MiniBusToolingQueryFilter { Status = status, Limit = 1 });
            var row = Assert.Single(result.Records);
            Assert.Equal(status, row.OutgoingMessageId);
            Assert.Equal(status, row.StatusName);
            Assert.Contains(rows, item => item.Id == row.Id && item.Status == row.Status);
        }

        var byId = rows.ToDictionary(row => row.OutgoingMessageId);
        Assert.Equal(future, byId["RetryScheduled"].NextAttemptUtc);
        var operation = new MiniBusToolingQueryFilter { OutboxOperationId = byId["Quarantined"].Id, Limit = 1 };
        var selected = await reader.ListAsync(operation);
        Assert.Equal("Quarantined", Assert.Single(selected.Records).OutgoingMessageId);
        Assert.False(selected.IsTruncated);
        Assert.Empty((await reader.ListAsync(operation with { Status = "Pending" })).Records);
        Assert.Equal(past, byId["Quarantined"].QuarantinedUtc);
        Assert.Equal("SQL_OUTBOX_DISPATCH_FAILED", byId["Quarantined"].LastErrorSummary);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(rows));
        Assert.True(byId["ExpiredClaim"].ClaimExpired);
        Assert.False(byId["Claimed"].ClaimExpired);
        Assert.True(byId["ExpiredClaim"].ClaimAge > TimeSpan.FromHours(1));

        IMiniBusOutboxToolingReader unknown = database.CreateReader();
        var claims = await unknown.ListAsync(new MiniBusToolingQueryFilter { Status = "Claimed" });
        Assert.Equal(2, claims.Records.Count);
        Assert.All(claims.Records, row => Assert.Null(row.ClaimExpired));
        Assert.False((await unknown.ListAsync(new MiniBusToolingQueryFilter { Status = "ExpiredClaim" })).IsSupported);
    }

    [SqlServerFact]
    public async Task Readers_MapSqlStateAndFilters()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertInboxAsync("Billing", "message-1", "correlation-1");
        await database.InsertOutboxAsync(
            "Billing",
            "message-1",
            "outgoing-1",
            "Send",
            "Contracts.CreateInvoice",
            "correlation-1",
            dispatchedUtc: null,
            lastError: null);
        await database.InsertSagaAsync("BillingSagaData", "correlation-1", isCompleted: false);
        var reader = database.CreateReader();

        var inbox = await reader.ListAsync(new MiniBusToolingQueryFilter
        {
            EndpointName = "Billing",
            MessageId = "message-1"
        });
        var outbox = await ((IMiniBusOutboxToolingReader)reader).ListAsync(new MiniBusToolingQueryFilter
        {
            CorrelationId = "correlation-1",
            Status = "Pending"
        });
        var sagas = await ((IMiniBusSagaToolingReader)reader).ListAsync(new MiniBusToolingQueryFilter
        {
            CorrelationId = "correlation-1",
            Status = "Active"
        });

        var inboxRecord = Assert.Single(inbox.Records);
        Assert.Equal("Billing", inboxRecord.EndpointName);
        Assert.Equal("message-1", inboxRecord.MessageId);
        Assert.Equal("correlation-1", inboxRecord.CorrelationId);

        var outboxRecord = Assert.Single(outbox.Records);
        Assert.Equal("outgoing-1", outboxRecord.OutgoingMessageId);
        Assert.Equal(MiniBusOutboxStatus.Pending, outboxRecord.Status);
        Assert.Equal("Contracts.CreateInvoice", outboxRecord.MessageType);

        var sagaRecord = Assert.Single(sagas.Records);
        Assert.Equal("BillingSagaData", sagaRecord.DataType);
        Assert.Equal(MiniBusSagaStatus.Active, sagaRecord.Status);
        Assert.NotEmpty(sagaRecord.Version);
    }

    [SqlServerFact]
    public async Task Timeline_AssemblesAvailableSqlFragmentsAndUnavailableProviders()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertInboxAsync("Billing", "message-1", "correlation-1");
        await database.InsertOutboxAsync(
            "Billing",
            "message-1",
            "outgoing-1",
            "Publish",
            "Contracts.InvoiceCreated",
            "correlation-1",
            dispatchedUtc: DateTimeOffset.UtcNow,
            lastError: null);
        await database.InsertSagaAsync("BillingSagaData", "correlation-1", isCompleted: true);
        var reader = database.CreateReader();

        var timeline = await reader.ReadAsync(new MiniBusTimelineQuery { MessageId = "message-1" });

        Assert.Contains(timeline.Fragments, fragment => fragment.Source == MiniBusTimelineSource.Inbox);
        Assert.Contains(timeline.Fragments, fragment => fragment.Source == MiniBusTimelineSource.Outbox);
        Assert.Contains(timeline.Fragments, fragment => fragment.Source == MiniBusTimelineSource.Saga);
        Assert.Contains(
            timeline.Sources,
            source => source.Source == MiniBusTimelineSource.Broker && !source.IsAvailable);
    }

    [SqlServerFact]
    public async Task Timeline_ReusesSingleSqlConnectionForSqlFragments()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertInboxAsync("Billing", "message-1", "correlation-1");
        await database.InsertOutboxAsync(
            "Billing",
            "message-1",
            "outgoing-1",
            "Publish",
            "Contracts.InvoiceCreated",
            "correlation-1",
            dispatchedUtc: DateTimeOffset.UtcNow,
            lastError: null);
        await database.InsertSagaAsync("BillingSagaData", "correlation-1", isCompleted: true);
        var connectionCreations = 0;
        var reader = database.CreateReader(() => connectionCreations++);

        var timeline = await reader.ReadAsync(new MiniBusTimelineQuery { MessageId = "message-1" });

        Assert.Equal(1, connectionCreations);
        Assert.Contains(timeline.Fragments, fragment => fragment.Source == MiniBusTimelineSource.Inbox);
        Assert.Contains(timeline.Fragments, fragment => fragment.Source == MiniBusTimelineSource.Outbox);
        Assert.Contains(timeline.Fragments, fragment => fragment.Source == MiniBusTimelineSource.Saga);
    }

    [SqlServerFact]
    public async Task Timeline_DefaultSqlReaderDoesNotAdvertiseUiSource()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertInboxAsync("Billing", "message-1", "correlation-1");
        var reader = database.CreateReader();

        var timeline = await reader.ReadAsync(new MiniBusTimelineQuery { MessageId = "message-1" });

        var uiSource = Assert.Single(
            timeline.Sources,
            source => source.Source == MiniBusTimelineSource.Ui);
        Assert.False(uiSource.IsAvailable);
        Assert.Contains("UI tooling provider", uiSource.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [SqlServerFact]
    public async Task Timeline_ResolvesCorrelationFromOutboxColumnWhenHeadersAreInvalid()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertOutboxRawHeadersAsync(
            "Billing",
            "message-1",
            "outgoing-1",
            "{not-json",
            correlationId: "correlation-from-column");
        await database.InsertSagaAsync("BillingSagaData", "correlation-from-column", isCompleted: true);
        var reader = database.CreateReader();

        var timeline = await reader.ReadAsync(new MiniBusTimelineQuery { MessageId = "message-1" });

        Assert.Contains(
            timeline.Fragments,
            fragment => fragment.Source == MiniBusTimelineSource.Saga
                        && fragment.Details["correlationId"] == "correlation-from-column");
        Assert.Contains(
            timeline.Fragments,
            fragment => fragment.Source == MiniBusTimelineSource.Outbox
                        && fragment.Details["correlationId"] == "correlation-from-column");
    }

    [SqlServerFact]
    public async Task TimelineLimitKeepsMostRecentFragmentsThenReturnsChronologicalOrder()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var older = DateTimeOffset.UtcNow.AddMinutes(-10);
        var newer = DateTimeOffset.UtcNow;
        await database.InsertInboxAsync(
            "Billing",
            "message-1",
            "correlation-1",
            processedUtc: older);
        await database.InsertOutboxAsync(
            "Billing",
            "message-1",
            "outgoing-new",
            "Publish",
            "Contracts.InvoiceCreated",
            "correlation-1",
            dispatchedUtc: newer,
            lastError: null,
            createdUtc: newer);
        var reader = database.CreateReader();

        var timeline = await reader.ReadAsync(new MiniBusTimelineQuery
        {
            MessageId = "message-1",
            Limit = 1
        });

        Assert.True(timeline.IsTruncated);
        var fragment = Assert.Single(timeline.Fragments);
        Assert.Equal(MiniBusTimelineSource.Outbox, fragment.Source);
        Assert.Equal("outgoing-new", fragment.Details["outgoingMessageId"]);
    }

    [SqlServerFact]
    public async Task UnsupportedSagaMessageIdFilter_FailsClearly()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var reader = database.CreateReader();

        var result = await ((IMiniBusSagaToolingReader)reader).ListAsync(
            new MiniBusToolingQueryFilter { MessageId = "message-1" });

        Assert.False(result.IsSupported);
        Assert.Contains("message id", result.UnsupportedReason, StringComparison.OrdinalIgnoreCase);
    }

    [SqlServerFact]
    public async Task OutboxFiltersCorrelationAndStatusBeforeApplyingLimit()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var now = DateTimeOffset.UtcNow;
        await database.InsertOutboxAsync(
            "Billing",
            "message-new-1",
            "outgoing-new-1",
            "Send",
            "Contracts.CreateInvoice",
            "other-correlation",
            dispatchedUtc: null,
            lastError: null,
            createdUtc: now);
        await database.InsertOutboxAsync(
            "Billing",
            "message-new-2",
            "outgoing-new-2",
            "Send",
            "Contracts.CreateInvoice",
            "other-correlation",
            dispatchedUtc: null,
            lastError: null,
            createdUtc: now.AddSeconds(-1));
        await database.InsertOutboxAsync(
            "Billing",
            "message-old-match",
            "outgoing-old-match",
            "Send",
            "Contracts.CreateInvoice",
            "target-correlation",
            dispatchedUtc: null,
            lastError: null,
            createdUtc: now.AddMinutes(-10));
        var reader = database.CreateReader();

        var result = await ((IMiniBusOutboxToolingReader)reader).ListAsync(
            new MiniBusToolingQueryFilter
            {
                CorrelationId = "target-correlation",
                Status = "Pending",
                Limit = 1
            });

        var record = Assert.Single(result.Records);
        Assert.Equal("outgoing-old-match", record.OutgoingMessageId);
    }

    [SqlServerFact]
    public async Task OutboxCorrelationFilterUsesIndexedColumn()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        Assert.True(await database.OutboxCorrelationIndexExistsAsync());
        await database.InsertOutboxRawHeadersAsync(
            "Billing",
            "bad-outbox-headers",
            "outgoing-bad-headers",
            "{not-json");
        await database.InsertOutboxAsync(
            "Billing",
            "message-1",
            "outgoing-1",
            "Send",
            "Contracts.CreateInvoice",
            "correlation-1",
            dispatchedUtc: null,
            lastError: null);
        var reader = database.CreateReader();

        var result = await ((IMiniBusOutboxToolingReader)reader).ListAsync(
            new MiniBusToolingQueryFilter
            {
                CorrelationId = "correlation-1"
            });

        var record = Assert.Single(result.Records);
        Assert.Equal("outgoing-1", record.OutgoingMessageId);
    }

    [SqlServerFact]
    public async Task OutboxStatusFiltersTreatWhitespaceLastErrorAsNoError()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertOutboxAsync(
            "Billing",
            "message-1",
            "outgoing-1",
            "Send",
            "Contracts.CreateInvoice",
            "correlation-1",
            dispatchedUtc: null,
            lastError: "   ");
        var reader = database.CreateReader();

        var pending = await ((IMiniBusOutboxToolingReader)reader).ListAsync(
            new MiniBusToolingQueryFilter
            {
                Status = "Pending"
            });
        var failed = await ((IMiniBusOutboxToolingReader)reader).ListAsync(
            new MiniBusToolingQueryFilter
            {
                Status = "Failed"
            });

        var record = Assert.Single(pending.Records);
        Assert.Equal(MiniBusOutboxStatus.Pending, record.Status);
        Assert.Null(record.LastErrorSummary);
        Assert.Empty(failed.Records);
    }

    [SqlServerFact]
    public async Task SagaFiltersStatusBeforeApplyingLimit()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var now = DateTimeOffset.UtcNow;
        await database.InsertSagaAsync(
            "BillingSagaData",
            "active-new-1",
            isCompleted: false,
            updatedUtc: now);
        await database.InsertSagaAsync(
            "BillingSagaData",
            "active-new-2",
            isCompleted: false,
            updatedUtc: now.AddSeconds(-1));
        await database.InsertSagaAsync(
            "BillingSagaData",
            "completed-old-match",
            isCompleted: true,
            updatedUtc: now.AddMinutes(-10));
        var reader = database.CreateReader();

        var result = await ((IMiniBusSagaToolingReader)reader).ListAsync(
            new MiniBusToolingQueryFilter
            {
                Status = "Completed",
                Limit = 1
            });

        var record = Assert.Single(result.Records);
        Assert.Equal("completed-old-match", record.CorrelationId);
        Assert.Equal(MiniBusSagaStatus.Completed, record.Status);
    }

    [SqlServerFact]
    public async Task MalformedHeaders_DoNotFailInboxOrOutboxQueries()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertInboxRawHeadersAsync(
            "Billing",
            "bad-inbox-headers",
            "{not-json");
        await database.InsertOutboxRawHeadersAsync(
            "Billing",
            "bad-outbox-headers",
            "outgoing-bad-headers",
            "[\"not\", \"an\", \"object\"]");
        await database.InsertOutboxRawHeadersAsync(
            "Billing",
            "malformed-outbox-headers",
            "outgoing-malformed-headers",
            "{not-json");
        await database.InsertOutboxAsync(
            "Billing",
            "good-outbox-headers",
            "outgoing-good-headers",
            "Send",
            "Contracts.CreateInvoice",
            "target-correlation",
            dispatchedUtc: null,
            lastError: null);
        var reader = database.CreateReader();

        var inbox = await reader.ListAsync(new MiniBusToolingQueryFilter
        {
            MessageId = "bad-inbox-headers"
        });
        var outbox = await ((IMiniBusOutboxToolingReader)reader).ListAsync(new MiniBusToolingQueryFilter
        {
            MessageId = "bad-outbox-headers"
        });
        var filteredOutbox = await ((IMiniBusOutboxToolingReader)reader).ListAsync(new MiniBusToolingQueryFilter
        {
            CorrelationId = "target-correlation"
        });

        var inboxRecord = Assert.Single(inbox.Records);
        var outboxRecord = Assert.Single(outbox.Records);
        var filteredOutboxRecord = Assert.Single(filteredOutbox.Records);
        Assert.Empty(inboxRecord.Headers);
        Assert.Empty(outboxRecord.Headers);
        Assert.Equal("outgoing-good-headers", filteredOutboxRecord.OutgoingMessageId);
    }

    [SqlServerFact]
    public async Task NullHeaders_DoNotFailInboxOrOutboxQueries()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.AllowNullHeadersAsync();
        await database.InsertInboxAsync("Billing", "null-inbox-headers", "correlation-1");
        await database.InsertOutboxAsync(
            "Billing",
            "null-outbox-headers",
            "outgoing-null-headers",
            "Send",
            "Contracts.CreateInvoice",
            "correlation-1",
            dispatchedUtc: null,
            lastError: null);
        await database.SetInboxHeadersNullAsync("Billing", "null-inbox-headers");
        await database.SetOutboxHeadersNullAsync("outgoing-null-headers");
        var reader = database.CreateReader();

        var inbox = await reader.ListAsync(new MiniBusToolingQueryFilter
        {
            MessageId = "null-inbox-headers"
        });
        var outbox = await ((IMiniBusOutboxToolingReader)reader).ListAsync(new MiniBusToolingQueryFilter
        {
            MessageId = "null-outbox-headers"
        });

        var inboxRecord = Assert.Single(inbox.Records);
        var outboxRecord = Assert.Single(outbox.Records);
        Assert.Empty(inboxRecord.Headers);
        Assert.Empty(outboxRecord.Headers);
    }

    [SqlServerFact]
    public async Task Headers_AreSanitizedToSafeSummary()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        var headersJson = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["MiniBus.CorrelationId"] = "correlation-1",
            ["Authorization"] = "Bearer secret-token",
            ["X-Api-Key"] = "secret-api-key",
            ["CustomerEmail"] = "customer@example.test"
        });
        await database.InsertInboxRawHeadersAsync(
            "Billing",
            "sensitive-inbox-headers",
            headersJson);
        await database.InsertOutboxRawHeadersAsync(
            "Billing",
            "sensitive-outbox-headers",
            "outgoing-sensitive-headers",
            headersJson);
        var reader = database.CreateReader();

        var inbox = await reader.ListAsync(new MiniBusToolingQueryFilter
        {
            MessageId = "sensitive-inbox-headers"
        });
        var outbox = await ((IMiniBusOutboxToolingReader)reader).ListAsync(new MiniBusToolingQueryFilter
        {
            MessageId = "sensitive-outbox-headers"
        });

        var inboxHeaders = Assert.Single(inbox.Records).Headers;
        var outboxHeaders = Assert.Single(outbox.Records).Headers;
        Assert.Single(inboxHeaders);
        Assert.Single(outboxHeaders);
        Assert.Equal("correlation-1", inboxHeaders["MiniBus.CorrelationId"]);
        Assert.Equal("correlation-1", outboxHeaders["MiniBus.CorrelationId"]);
        Assert.DoesNotContain("Authorization", inboxHeaders.Keys);
        Assert.DoesNotContain("Authorization", outboxHeaders.Keys);
        Assert.DoesNotContain("X-Api-Key", inboxHeaders.Keys);
        Assert.DoesNotContain("X-Api-Key", outboxHeaders.Keys);
        Assert.DoesNotContain("CustomerEmail", inboxHeaders.Keys);
        Assert.DoesNotContain("CustomerEmail", outboxHeaders.Keys);
    }

    [SqlServerFact]
    public async Task InboxCorrelationIdFallsBackToHeadersWhenColumnIsBlank()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertInboxRawHeadersAsync(
            "Billing",
            "blank-correlation-column",
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["MiniBus.CorrelationId"] = "header-correlation"
            }),
            correlationId: "   ");
        var reader = database.CreateReader();

        var inbox = await reader.ListAsync(new MiniBusToolingQueryFilter
        {
            MessageId = "blank-correlation-column"
        });
        var filteredInbox = await reader.ListAsync(new MiniBusToolingQueryFilter
        {
            CorrelationId = "header-correlation"
        });

        var record = Assert.Single(inbox.Records);
        Assert.Equal("header-correlation", record.CorrelationId);
        var filteredRecord = Assert.Single(filteredInbox.Records);
        Assert.Equal("blank-correlation-column", filteredRecord.MessageId);
    }

    [SqlServerFact]
    public async Task LastErrorSummary_RedactsSensitiveValues()
    {
        await using var database = await _fixture.CreateDatabaseAsync();
        await database.InsertOutboxAsync(
            "Billing",
            "failed-message",
            "outgoing-failed-message",
            "Send",
            "Contracts.CreateInvoice",
            "correlation-1",
            dispatchedUtc: null,
            lastError:
                """
                Login failed. Password=super-secret; SharedAccessKey=servicebus-key; Authorization=Bearer auth-token {"clientSecret":"json-secret"} bearer runtime-token
                """);
        var reader = database.CreateReader();

        var outbox = await ((IMiniBusOutboxToolingReader)reader).ListAsync(new MiniBusToolingQueryFilter
        {
            MessageId = "failed-message"
        });

        var record = Assert.Single(outbox.Records);
        Assert.Equal(MiniBusOutboxStatus.Failed, record.Status);
        Assert.Equal("SQL_OUTBOX_DISPATCH_FAILED", record.LastErrorSummary);
        Assert.DoesNotContain("super-secret", record.LastErrorSummary);
        Assert.DoesNotContain("servicebus-key", record.LastErrorSummary);
        Assert.DoesNotContain("auth-token", record.LastErrorSummary);
        Assert.DoesNotContain("json-secret", record.LastErrorSummary);
        Assert.DoesNotContain("runtime-token", record.LastErrorSummary);
    }
}
