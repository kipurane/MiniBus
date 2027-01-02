using static MiniBus.Tooling.Web.Tests.LocalToolingRequest;
using System.Net;
using System.Text.Json;
using Azure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.Tooling.AzureServiceBus;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;

namespace MiniBus.Tooling.Web.Tests;

public sealed class DeadLetterEndpointTests
{
    [Fact]
    public async Task SampleExporter_ReportsCoverageThroughDashboard()
    {
        await using var app = CreateApp();
        await MiniBus.Tests.SampleHealthScenario.ExerciseAsync(async (path, _) =>
        {
            app.Configuration["MiniBus:Tooling:ProcessingFile"] = path;
            var result = await GetAsync(app, "", path: "/api/tooling/health");
            Assert.Equal(200, result.Status);
            return JsonSerializer.Deserialize<JsonElement>(result.Body).GetProperty("processing");
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("?since=2026-01-02T03%3A04%3A05.1234567%2B00%3A00")]
    public async Task Health_UnconfiguredSourcesAreNullAndProtectedByAccessFilter(string query)
    {
        await using var app = CreateApp();
        var result = await GetAsync(app, query, path: "/api/tooling/health");
        Assert.Equal(200, result.Status);
        Assert.Equal("""{"sql":null,"broker":null,"processing":null}""", result.Body);
    }

    [Fact]
    public async Task Health_RechecksProcessingAgeAfterExporterRecovery()
    {
        await using var app = CreateApp();
        var path = Path.GetTempFileName();
        app.Configuration["MiniBus:Tooling:ProcessingFile"] = path;
        async Task<JsonElement> ProcessingAsync()
        {
            var result = await GetAsync(app, "", path: "/api/tooling/health");
            Assert.Equal(200, result.Status);
            return JsonSerializer.Deserialize<JsonElement>(result.Body).GetProperty("processing");
        }

        try
        {
            await File.WriteAllTextAsync(path, """
                {"observedUtc":"2020-01-01T00:00:00Z","endpoints":[{"endpointName":"Billing","failures":0}]}
                """);
            var old = await ProcessingAsync();
            Assert.True(old.GetProperty("isStale").GetBoolean());
            Assert.Equal(0, old.GetProperty("endpoints")[0].GetProperty("failures").GetInt32());

            File.Delete(path);
            Assert.Equal(JsonValueKind.Null, (await ProcessingAsync()).ValueKind);

            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
            {
                observedUtc = DateTimeOffset.UtcNow, isStale = true,
                endpoints = new[] { new { endpointName = "Billing", failures = 1, failedMessageId = "invoice" } }
            }));
            var current = await ProcessingAsync();
            Assert.False(current.GetProperty("isStale").GetBoolean());
            Assert.Equal(1, current.GetProperty("endpoints")[0].GetProperty("failures").GetInt32());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Configuration_RegistersEachReaderIndependently(bool sql, bool broker)
    {
        await using var app = CreateApp(sql: sql, broker: broker
            ? "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=listen;SharedAccessKey=dGVzdA=="
            : "");
        Assert.Equal(sql, app.Services.GetRequiredService<IMiniBusTimelineToolingReader>() is SqlMiniBusToolingReader);
        Assert.Equal(broker, app.Services.GetService<IMiniBusDeadLetterReader>() is AzureServiceBusDeadLetterReader);
        if (!broker)
        {
            var response = await GetAsync(app, "?queue=billing");
            Assert.Equal(503, response.Status);
            Assert.Contains("not configured", response.Body);
        }
    }

    [Theory]
    [InlineData("?queue=billing", null, 20)]
    [InlineData("?topic=events&subscription=billing&limit=1", "events", 1)]
    [InlineData("?queue=billing&limit=100", null, 100)]
    public async Task Peek_RepeatsOnlyRequestedSampleAndPreservesSequence(string query, string? topic, int limit)
    {
        var reader = new Reader();
        await using var app = CreateApp(reader);
        using var cancellation = new CancellationTokenSource();
        for (var i = 0; i < 2; i++)
        {
            var response = await GetAsync(app, query, cancellation.Token);
            Assert.Equal(200, response.Status);
            Assert.Equal(("billing", topic, limit, cancellation.Token), reader.Last);
            using var json = JsonDocument.Parse(response.Body);
            Assert.Equal(limit, json.RootElement.GetArrayLength());
            var item = json.RootElement[0];
            Assert.Equal(["messageId", "correlationId", "enqueuedUtc", "sequenceNumber", "messageIdentity"],
                item.EnumerateObject().Select(property => property.Name));
            Assert.Equal("9223372036854775807", item.GetProperty("sequenceNumber").GetString());
        }
        Assert.Equal(2, reader.Calls);
    }

    [Theory]
    [InlineData("?queue=q&groups=yes")]
    [InlineData("")]
    [InlineData("?queue=%20")]
    [InlineData("?topic=t")]
    [InlineData("?subscription=s")]
    [InlineData("?queue=q&topic=t&subscription=s")]
    [InlineData("?queue=q&queue=q")]
    [InlineData("?queue=q&limit=0")]
    [InlineData("?queue=q&limit=101")]
    [InlineData("?queue=q&limit=2&limit=1")]
    [InlineData("?queue=q&limit=text")]
    [InlineData("?queue=q&connectionString=private")]
    public async Task InvalidQuery_NeverPeeks(string query)
    {
        var reader = new Reader();
        await using var app = CreateApp(reader);
        var response = await GetAsync(app, query);
        Assert.Equal(400, response.Status);
        Assert.DoesNotContain("private", response.Body);
        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task Peek_PropagatesCancellation()
    {
        await using var app = CreateApp(new Reader());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GetAsync(app, "?queue=q", new CancellationToken(true)));
    }

    [Theory]
    [InlineData(0, "[]")]
    [InlineData(403, "denied")]
    [InlineData(404, "not found")]
    [InlineData(503, "Could not reach")]
    [InlineData(-1, "Service Bus")]
    public async Task Peek_DistinguishesEmptyFromSanitizedFailures(int status, string expected)
    {
        await using var app = status == -1 ? CreateApp(broker: "private") : CreateApp(new Reader(status));
        var response = await GetAsync(app, "?queue=q");
        Assert.Equal(status == 0 ? 200 : 503, response.Status);
        Assert.Contains(expected, response.Body);
        Assert.DoesNotContain("private", response.Body);
    }

    [Fact]
    public async Task Groups_UseOneBoundedSubscriptionPeekAndIndependentDepth()
    {
        const string trace = "1234567890abcdef1234567890abcdef";
        var item = new MiniBusDeadLetterMessage("id", null, DateTimeOffset.UnixEpoch, long.MaxValue, "Order")
        {
            Category = DeadLetterCategory.Expired, DeliveryCount = 5, TraceId = trace
        };
        var reader = new Reader(items: [
            item, item with { EnqueuedUtc = default, TraceId = "private", SequenceNumber = 2 },
            item with { EnqueuedUtc = item.EnqueuedUtc.AddHours(1), SequenceNumber = 3 },
            item with { SequenceNumber = 4, TraceId = null },
            item with { MessageIdentity = null, SequenceNumber = 5 },
            item with { Category = DeadLetterCategory.Other, SequenceNumber = 6 },
            item with { MessageId = "outside" }
        ]);
        var inventory = new Inventory();
        await using var app = CreateApp(reader, inventory: inventory);
        app.Configuration["MiniBus:Tooling:ServiceBus:TraceBase"] = "https://viewer.test/trace/";
        var result = await GetAsync(app, "?topic=events&subscription=billing&limit=6&groups=true");
        Assert.Equal(200, result.Status);
        Assert.Equal(1, reader.Calls);
        Assert.Equal(("billing", "events", 6), (reader.Last.Item1, reader.Last.Item2, reader.Last.Item3));
        Assert.Equal("events", inventory.Topic);
        Assert.DoesNotContain("outside", result.Body);
        Assert.DoesNotContain("private", result.Body);
        var report = JsonSerializer.Deserialize<JsonElement>(result.Body);
        Assert.Equal(42, report.GetProperty("depth").GetProperty("count").GetInt64());
        Assert.Equal(6, report.GetProperty("messages").GetArrayLength());
        var groups = report.GetProperty("groups");
        Assert.Equal([4, 1, 1], groups.EnumerateArray().Select(g => g.GetProperty("count").GetInt32()));
        Assert.Equal("Expired", groups[0].GetProperty("reason").GetString());
        Assert.Equal("Order", groups[0].GetProperty("messageType").GetString());
        Assert.Null(groups[1].GetProperty("messageType").GetString());
        Assert.Equal("Other", groups[2].GetProperty("reason").GetString());
        Assert.Equal(3, groups[0].GetProperty("samples").GetArrayLength());
        var hours = groups[0].GetProperty("enqueuedByHourUtc");
        Assert.Equal(2, hours.GetProperty("1970-01-01T00:00:00+00:00").GetInt32());
        Assert.Equal(1, hours.GetProperty("1970-01-01T01:00:00+00:00").GetInt32());
        Assert.Equal(1, groups[0].GetProperty("missingEnqueueCount").GetInt32());
        var sample = groups[0].GetProperty("samples")[1];
        Assert.Equal("9223372036854775807", sample.GetProperty("sequenceNumber").GetString());
        Assert.Equal(5, sample.GetProperty("deliveryCount").GetInt32());
        Assert.Equal($"https://viewer.test/trace/{trace}", sample.GetProperty("traceLink").GetString());
    }

    [Theory]
    [InlineData("localhost:5300", true)]
    [InlineData("other:5300", false)]
    public async Task Groups_CheckInventoryNamespace(string host, bool matches)
    {
        const string listen = "Endpoint=sb://localhost;UseDevelopmentEmulator=true";
        await using var app = CreateApp(new Reader(), broker: listen, inventory: new Inventory(),
            management: $"Endpoint=sb://{host};UseDevelopmentEmulator=true");
        // A reload cannot change the namespace of already registered readers.
        app.Configuration["MiniBus:Tooling:ServiceBus:ManagementConnectionString"] = listen;
        var result = await GetAsync(app, "?queue=billing&groups=true&limit=1");
        Assert.Equal(matches, JsonSerializer.Deserialize<JsonElement>(result.Body)
            .GetProperty("depth").ValueKind == JsonValueKind.Object);
    }

    [Theory]
    [InlineData(InventoryMode.Measured, "0")]
    [InlineData(InventoryMode.Missing, null)]
    [InlineData(InventoryMode.Denied, null)]
    public async Task Groups_KeepEmptySampleWhenDepthIsZeroMissingOrDenied(InventoryMode mode, string? expected)
    {
        await using var app = CreateApp(new Reader(0), inventory: new Inventory(mode));
        var result = await GetAsync(app, "?queue=billing&groups=true");
        Assert.Equal(200, result.Status);
        var report = JsonSerializer.Deserialize<JsonElement>(result.Body);
        Assert.Empty(report.GetProperty("groups").EnumerateArray());
        var depth = report.GetProperty("depth");
        Assert.Equal(expected, depth.ValueKind == JsonValueKind.Null ? null : depth.GetProperty("count").GetRawText());
        Assert.DoesNotContain("private", result.Body);
    }

    [Theory]
    [InlineData("http://viewer.test")]
    [InlineData("https://private@viewer.test")]
    [InlineData("https://viewer.test/?private")]
    [InlineData("https://viewer.test/#private")]
    public async Task Groups_OmitUnsafeViewerAndRetainUnknownTimes(string viewer)
    {
        var item = new MiniBusDeadLetterMessage("id", null, default, 1, null) { TraceId = new string('a', 32) };
        await using var app = CreateApp(new Reader(items: [item]));
        app.Configuration["MiniBus:Tooling:ServiceBus:TraceBase"] = viewer;
        var result = await GetAsync(app, "?queue=billing&groups=true");
        Assert.Contains("\"traceLink\":null", result.Body);
        Assert.Contains("\"depth\":null", result.Body);
        Assert.Contains("\"missingEnqueueCount\":1", result.Body);
        Assert.DoesNotContain("private", result.Body);
    }

    [Fact]
    public async Task Groups_PreservePopulatedSampleWhenInventoryFails()
    {
        await using var app = CreateApp(new Reader(), inventory: new Inventory(InventoryMode.Denied));
        var result = await GetAsync(app, "?queue=billing&groups=true&limit=1");
        var report = JsonSerializer.Deserialize<JsonElement>(result.Body);
        Assert.Equal(JsonValueKind.Null, report.GetProperty("depth").ValueKind);
        Assert.Equal(1, report.GetProperty("groups")[0].GetProperty("count").GetInt32());
        Assert.DoesNotContain("private", result.Body);
    }

    [Fact]
    public async Task Groups_InventoryTimeoutPreservesMessagesAndGroupsWithoutDepth()
    {
        var inventory = new WaitingInventory();
        await using var app = CreateApp(new Reader(), inventory: inventory);
        var request = GetAsync(app, "?queue=billing&groups=true&limit=1");
        var token = await inventory.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var result = await request.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(token.IsCancellationRequested);
        Assert.Equal(200, result.Status);
        var report = JsonSerializer.Deserialize<JsonElement>(result.Body);
        Assert.Equal(JsonValueKind.Null, report.GetProperty("depth").ValueKind);
        var message = Assert.Single(report.GetProperty("messages").EnumerateArray());
        Assert.Equal("id", message.GetProperty("messageId").GetString());
        var group = Assert.Single(report.GetProperty("groups").EnumerateArray());
        Assert.Equal("event", group.GetProperty("messageType").GetString());
        Assert.Equal(1, group.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Groups_CallerCancellationDuringInventoryReadPropagates()
    {
        var inventory = new WaitingInventory();
        await using var app = CreateApp(new Reader(), inventory: inventory);
        using var caller = new CancellationTokenSource();
        var request = GetAsync(app, "?queue=billing&groups=true&limit=1", caller.Token);
        var token = await inventory.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(token.IsCancellationRequested);
        Assert.False(request.IsCompleted);

        caller.Cancel();

        Assert.True(token.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    private sealed class WaitingInventory : IMiniBusBrokerInventoryReader
    {
        public TaskCompletionSource<CancellationToken> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<MiniBusBrokerEntity>> ListQueuesAsync(CancellationToken cancellationToken = default)
        {
            Started.SetResult(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return [];
        }

        public Task<IReadOnlyList<MiniBusBrokerEntity>> ListTopicsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MiniBusBrokerEntity>> ListSubscriptionsAsync(
            string topic, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    public enum InventoryMode { Measured, Missing, Denied }

    private sealed class Inventory(InventoryMode mode = InventoryMode.Measured) : IMiniBusBrokerInventoryReader
    {
        public string? Topic { get; private set; }

        public Task<IReadOnlyList<MiniBusBrokerEntity>> ListQueuesAsync(CancellationToken cancellationToken = default) =>
            mode == InventoryMode.Denied ? throw new RequestFailedException(403, "private") :
            Task.FromResult<IReadOnlyList<MiniBusBrokerEntity>>([
                new("other", DeadLetterMessageCount: 9), new("billing", ActiveMessageCount: 12, DeadLetterMessageCount: mode == InventoryMode.Measured ? 0 : null)]);

        public Task<IReadOnlyList<MiniBusBrokerEntity>> ListTopicsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MiniBusBrokerEntity>> ListSubscriptionsAsync(string topic, CancellationToken cancellationToken = default)
        {
            Topic = topic;
            return Task.FromResult<IReadOnlyList<MiniBusBrokerEntity>>([
                new("billing", "other", 2, 8), new("billing", "events", 3, 42)]);
        }
    }

    private static WebApplication CreateApp(Reader? reader = null, bool sql = false, string broker = "",
        IMiniBusBrokerInventoryReader? inventory = null, string management = "")
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "true";
        builder.Configuration["MiniBus:Tooling:Sql:ConnectionString"] = sql ? "Server=localhost;Database=test" : "";
        builder.Configuration["MiniBus:Tooling:ServiceBus:ConnectionString"] = broker;
        builder.Configuration["MiniBus:Tooling:ServiceBus:ManagementConnectionString"] = management;
        if (inventory != null)
            builder.Services.AddSingleton(inventory);
        if (reader != null)
        {
            builder.Services.AddSingleton<IMiniBusDeadLetterReader>(reader);
        }
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        return app;
    }

    private sealed class Reader(int? status = null, MiniBusDeadLetterMessage[]? items = null) : IMiniBusDeadLetterReader
    {
        public int Calls { get; private set; }
        public (string, string?, int, CancellationToken) Last { get; private set; }

        public Task<IReadOnlyList<MiniBusDeadLetterMessage>> PeekAsync(
            string entityName, string? topic, int limit, CancellationToken cancellationToken = default)
        {
            Calls++;
            Last = (entityName, topic, limit, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (status > 0)
            {
                throw new RequestFailedException(status.Value, "private");
            }
            var item = new MiniBusDeadLetterMessage("id", "order", DateTimeOffset.UnixEpoch, long.MaxValue, "event");
            return Task.FromResult<IReadOnlyList<MiniBusDeadLetterMessage>>(
                status == 0 ? [] : items ?? Enumerable.Repeat(item, limit + 1).ToArray());
        }
    }
}
