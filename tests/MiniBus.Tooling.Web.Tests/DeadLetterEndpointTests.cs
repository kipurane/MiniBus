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

    [Fact]
    public async Task Health_UnconfiguredSourcesAreNullAndProtectedByAccessFilter()
    {
        await using var app = CreateApp();
        var result = await GetAsync(app, "", path: "/api/tooling/health");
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

    private static WebApplication CreateApp(Reader? reader = null, bool sql = false, string broker = "")
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "true";
        builder.Configuration["MiniBus:Tooling:Sql:ConnectionString"] = sql ? "Server=localhost;Database=test" : "";
        builder.Configuration["MiniBus:Tooling:ServiceBus:ConnectionString"] = broker;
        if (reader != null)
        {
            builder.Services.AddSingleton<IMiniBusDeadLetterReader>(reader);
        }
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        return app;
    }

    private static async Task<(int Status, string Body)> GetAsync(WebApplication app, string query,
        CancellationToken token = default, string path = "/api/tooling/dead-letters")
    {
        var route = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(endpoint => endpoint.RoutePattern.RawText == path);
        var http = new DefaultHttpContext { RequestServices = app.Services, RequestAborted = token };
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        http.Request.Host = new HostString("localhost");
        http.Request.Method = HttpMethods.Get;
        http.Request.QueryString = new QueryString(query);
        using var stream = new MemoryStream();
        http.Response.Body = stream;
        await route.RequestDelegate!(http);
        Assert.Equal("no-store", http.Response.Headers.CacheControl.ToString());
        return (http.Response.StatusCode, System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    private sealed class Reader(int? status = null) : IMiniBusDeadLetterReader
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
                status == 0 ? [] : Enumerable.Repeat(item, limit + 1).ToArray());
        }
    }
}
