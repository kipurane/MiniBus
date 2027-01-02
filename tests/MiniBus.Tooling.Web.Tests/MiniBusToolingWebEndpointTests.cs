using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Web;

namespace MiniBus.Tooling.Web.Tests;

public sealed class MiniBusToolingWebEndpointTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Session_ReportsOnlyConfiguredLocalBindings(bool configured)
    {
        var builder = WebApplication.CreateBuilder();
        var settings = builder.Configuration.GetSection("MiniBus:Tooling");
        settings["AllowLocalAccess"] = "true";
        settings["Sql:CatalogEnvironment"] = "dev";
        settings["Sql:ExclusiveSagaOwner"] = "Billing";
        settings["ServiceBus:CatalogEnvironment"] = "trial";
        if (configured)
        {
            settings["Sql:ConnectionString"] = "Server=private-host";
            settings["ServiceBus:FullyQualifiedNamespace"] = "private-host.servicebus.windows.net";
        }
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        await using var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        settings["Sql:CatalogEnvironment"] = "changed";
        var result = await LocalToolingRequest.GetAsync(app, "", path: "/api/tooling/session");
        Assert.Equal(200, result.Status);
        Assert.DoesNotContain("private-host", result.Body);
        using var document = JsonDocument.Parse(result.Body);
        var bindings = document.RootElement.GetProperty("bindings");
        Assert.Equal(configured ? "dev" : null, bindings.GetProperty("sqlEnvironment").GetString());
        Assert.Equal(configured ? "Billing" : null, bindings.GetProperty("sagaOwner").GetString());
        Assert.Equal(configured ? "trial" : null, bindings.GetProperty("brokerEnvironment").GetString());
    }

    [Theory]
    [InlineData("ΟΣΑ+1/dev.test_a-b", true)]
    [InlineData("dev team", false)]
    [InlineData("dev=", false)]
    [InlineData("x", true, 256)]
    [InlineData("x", false, 257)]
    public async Task CatalogActivity_MatchesCatalogIdentifierRules(string value, bool valid, int length = 0)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "true";
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        await using var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        var path = Path.GetTempFileName();
        try
        {
            app.Configuration["MiniBus:Tooling:ActivityFile"] = path;
            var name = value.PadRight(length, 'x');
            foreach (var (environment, endpoint) in new[] { (name, "Billing"), ("dev", name) })
            {
                var catalog = $$"""
                    {"version":1,"replicas":[{"environment":"{{environment}}","endpoint":"{{endpoint}}","persistence":"Disabled",
                     "dispatcher":null,"inputs":[],"handlers":[],"routes":[]}]}
                    """;
                if (valid)
                    Assert.Single(MiniBusEndpointCatalog.Load(catalog));
                else
                    Assert.Throws<InvalidDataException>(() => MiniBusEndpointCatalog.Load(catalog));

                await File.WriteAllTextAsync(path, $$"""
                    {"startUtc":"2026-01-01T10:00:00Z","endUtc":"2026-01-01T11:00:00Z",
                     "endpoints":[{"environment":"{{environment}}","endpoint":"{{endpoint}}","attempts":0,"failures":0,"isTruncated":false}]}
                    """);
                var result = await LocalToolingRequest.GetAsync(app, "", path: "/api/tooling/catalog/activity");
                Assert.Equal(valid ? 200 : 503, result.Status);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task CatalogActivity_RequiresCompleteWindowAndUniqueScopedCounts()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "true";
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        await using var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        const string key = "MiniBus:Tooling:ActivityFile";
        Task<(int Status, string Body)> Read() => LocalToolingRequest.GetAsync(app, "", path: "/api/tooling/catalog/activity");
        app.Configuration[key] = "";
        Assert.Equal(404, (await Read()).Status);
        var path = Path.GetTempFileName();
        try
        {
            app.Configuration[key] = path;
            const string sample = """
                {"environment":"dev","endpoint":"Billing","attempts":2,"failures":1,"isTruncated":false}
                """;
            var json = $$"""
                {"startUtc":"2026-01-01T10:00:00Z","endUtc":"2026-01-01T11:00:00Z",
                 "endpoints":[{{sample}},{{sample.Replace("dev", "prod")}}]}
                """;
            await File.WriteAllTextAsync(path, json);
            var result = await Read();
            Assert.Equal(200, result.Status);
            var rows = JsonSerializer.Deserialize<JsonElement>(result.Body).GetProperty("endpoints");
            Assert.Equal(2, rows.GetArrayLength());
            Assert.Equal(1, rows[0].GetProperty("failures").GetInt32());
            Assert.False(rows[1].GetProperty("isTruncated").GetBoolean());

            foreach (var invalid in new[] { "private", json.Replace("prod", "dev"), json.Replace("11:00", "09:00"),
                json.Replace("00Z", "00"), json.Replace("dev", "secret=value"),
                json.Replace("2026", "9999"), json.Replace("attempts", "missing"), json.Replace("isTruncated", "missing"),
                json.Replace(":2,", ":0,"), json.Replace(":1,", ":-1,") })
            {
                await File.WriteAllTextAsync(path, invalid);
                var error = await Read();
                Assert.Equal(503, error.Status);
                Assert.DoesNotContain("private", error.Body);
                Assert.DoesNotContain(path, error.Body);
            }
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Equal(503, (await Read()).Status);
    }

    [Fact]
    public async Task Catalog_ReadsLocalDeclarationsAndHandlesUnavailableFiles()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "true";
        builder.Configuration["MiniBus:Tooling:Sql:ConnectionString"] = "";
        builder.Configuration["MiniBus:Tooling:ServiceBus:ConnectionString"] = "";
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        await using var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        const string key = "MiniBus:Tooling:CatalogFile";
        Task<(int Status, string Body)> Read() => LocalToolingRequest.GetAsync(app, "", path: "/api/tooling/catalog");
        app.Configuration[key] = "";
        Assert.Equal(404, (await Read()).Status);
        var path = Path.GetTempFileName();
        try
        {
            app.Configuration[key] = path;
            await File.WriteAllTextAsync(path, "private data");
            var unavailable = await Read();
            Assert.Equal(503, unavailable.Status);
            Assert.DoesNotContain("private", unavailable.Body);
            Assert.DoesNotContain(path, unavailable.Body);
            await File.WriteAllTextAsync(path, """
                {"version":1,"replicas":[{"environment":"dev","endpoint":"Producer","persistence":"Disabled",
                 "dispatcher":null,"inputs":[],"handlers":[],"routes":[]},
                 {"environment":"dev","endpoint":"Producer","persistence":"InboxOnly",
                 "dispatcher":null,"inputs":[],"handlers":[],"routes":[]}]}
                """);
            var result = await Read();
            Assert.Equal(200, result.Status);
            var endpoint = JsonSerializer.Deserialize<JsonElement>(result.Body)[0];
            Assert.Equal("Producer", endpoint.GetProperty("endpoint").GetString());
            Assert.True(endpoint.GetProperty("hasConflict").GetBoolean());
            Assert.Equal(2, endpoint.GetProperty("replicaCount").GetInt32());
            Assert.Equal(2, endpoint.GetProperty("variants").GetArrayLength());
            var original = endpoint.GetProperty("variants").GetRawText();
            foreach (var context in new[] { "Sales", "Operations" })
            {
                await File.WriteAllTextAsync(path, $$"""
                    {"version":2,"replicas":{{original}},"metadata":[
                      {"environment":"dev","endpoint":"Producer","context":"{{context}}"}]}
                    """);
                var moved = await Read();
                Assert.Equal(200, moved.Status);
                var current = JsonSerializer.Deserialize<JsonElement>(moved.Body)[0];
                Assert.Equal(context, current.GetProperty("metadata").GetProperty("context").GetString());
                Assert.Equal(original, current.GetProperty("variants").GetRawText());
            }
        }
        finally
        {
            File.Delete(path);
        }
        Assert.Equal(503, (await Read()).Status);
    }

    [Fact]
    public async Task ApiSurface_RejectsAnonymousRequestsOnEveryRouteByDefault()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "false";
        builder.Configuration["MiniBus:Tooling:Sql:ConnectionString"] = "";
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        await using var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.Equal(17, routes.Length);

        foreach (var route in routes)
        {
            var http = new DefaultHttpContext { RequestServices = app.Services };
            http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
            http.Request.Host = new HostString("localhost");
            http.Request.Method = HttpMethods.Get;
            foreach (var parameter in route.RoutePattern.Parameters)
            {
                http.Request.RouteValues[parameter.Name] = "test";
            }

            await route.RequestDelegate!(http);
            Assert.Equal(StatusCodes.Status403Forbidden, http.Response.StatusCode);
        }
    }

    [Fact]
    public async Task ListInbox_ReturnsReadOnlyToolingRecords()
    {
        var reader = new RecordingToolingReader(
            inbox: new[]
            {
                new MiniBusInboxRecord(
                    "Billing",
                    "message-1",
                    new DateTimeOffset(2026, 5, 27, 10, 0, 0, TimeSpan.Zero),
                    "correlation-1",
                    new Dictionary<string, string>())
            });

        var result = await MiniBusToolingWebEndpoints.ListInboxAsync(
            new MiniBusToolingQueryParameters { Endpoint = "Billing" },
            reader);

        var response = await ExecuteAsync(result);

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("message-1", response.Body, StringComparison.Ordinal);
        Assert.Equal("Billing", reader.LastInboxFilter?.EndpointName);
    }

    [Fact]
    public async Task DetailEndpoint_ReturnsMatchingRecordOrNotFound()
    {
        var reader = new RecordingToolingReader(
            outbox: new[]
            {
                new MiniBusOutboxRecord(
                    Guid.Parse("4d7477b4-0d49-4b78-9d63-7f9f21b2d3f8"),
                    "outgoing-1",
                    "Billing",
                    "incoming-1",
                    "publish",
                    "InvoiceCreated",
                    null,
                    new DateTimeOffset(2026, 5, 27, 10, 0, 0, TimeSpan.Zero),
                    null,
                    null,
                    3,
                    "SQL_OUTBOX_DISPATCH_FAILED",
                    MiniBusOutboxStatus.Quarantined,
                    new Dictionary<string, string>())
                {
                    QuarantinedUtc = new DateTimeOffset(2026, 5, 27, 11, 0, 0, TimeSpan.Zero)
                }
            });

        var found = await MiniBusToolingWebEndpoints.GetOutboxDetailAsync(
            "outgoing-1",
            new MiniBusToolingQueryParameters { Status = "Quarantined" },
            reader);
        Assert.Equal("Quarantined", reader.LastOutboxFilter?.Status);
        var response = await ExecuteAsync(found);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("\"statusName\":\"Quarantined\"", response.Body);
        Assert.Contains("\"quarantinedUtc\":\"2026-05-27T11:00:00", response.Body);
        Assert.Contains("SQL_OUTBOX_DISPATCH_FAILED", response.Body);

        var missing = await MiniBusToolingWebEndpoints.GetOutboxDetailAsync(
            "missing",
            new MiniBusToolingQueryParameters(),
            reader);

        Assert.Equal(StatusCodes.Status404NotFound, (await ExecuteAsync(missing)).StatusCode);
        Assert.Equal(1, reader.LastOutboxFilter?.Limit);
    }

    [Fact]
    public async Task TimelineEndpoint_ReturnsFragmentsAndSourceAvailability()
    {
        var reader = new RecordingToolingReader(
            timeline: new MiniBusMessageTimeline(
                new MiniBusTimelineQuery { CorrelationId = "correlation-1" },
                new[]
                {
                    new MiniBusTimelineFragment(
                        MiniBusTimelineSource.Inbox,
                        "processed",
                        new DateTimeOffset(2026, 5, 27, 10, 0, 0, TimeSpan.Zero),
                        "Inbox processed message-1",
                        new Dictionary<string, string>())
                },
                new[]
                {
                    new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Inbox, true),
                    new MiniBusTimelineSourceAvailability(
                        MiniBusTimelineSource.Broker,
                        false,
                        "Azure Service Bus tooling provider is not configured.")
                }));

        var result = await MiniBusToolingWebEndpoints.GetCorrelationTimelineAsync(
            "correlation-1",
            new MiniBusToolingQueryParameters(),
            reader);
        var response = await ExecuteAsync(result);

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Contains("Inbox processed message-1", response.Body, StringComparison.Ordinal);
        Assert.Contains("Azure Service Bus tooling provider is not configured.", response.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnsupportedProvider_ReturnsProblemWithoutCredentials()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MiniBus:Tooling:Sql:ConnectionString"] = ""
                })
                .Build());
        services.AddMiniBusToolingWeb(services.BuildServiceProvider().GetRequiredService<IConfiguration>());
        await using var provider = services.BuildServiceProvider();
        var reader = provider.GetRequiredService<IMiniBusInboxToolingReader>();

        var result = await MiniBusToolingWebEndpoints.ListInboxAsync(
            new MiniBusToolingQueryParameters(),
            reader);
        var response = await ExecuteAsync(result);

        Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
        Assert.DoesNotContain("Password=", response.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiSurface_ExposesOnlyGetRoutes()
    {
        var builder = WebApplication.CreateBuilder();
        var app = builder.Build();

        app.MapMiniBusToolingWebApi();

        var routes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/tooling", StringComparison.Ordinal) == true)
            .ToArray();

        Assert.NotEmpty(routes);
        Assert.All(routes, route =>
        {
            var methods = route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            Assert.NotNull(methods);
            Assert.All(methods!, method => Assert.Equal(HttpMethods.Get, method));
        });
        Assert.DoesNotContain(routes, route => ContainsMutatingSegment(route.RoutePattern.RawText));
    }

    private static bool ContainsMutatingSegment(string? route)
    {
        return route is not null
               && new[] { "drain", "retry", "resubmit", "replay", "delete", "purge" }
                   .Any(segment => route.Contains(segment, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<(int StatusCode, string Body)> ExecuteAsync(IResult result)
    {
        var context = new DefaultHttpContext();
        context.RequestServices = new ServiceCollection()
            .AddLogging()
            .AddOptions()
            .BuildServiceProvider();
        await using var body = new MemoryStream();
        context.Response.Body = body;

        await result.ExecuteAsync(context);

        body.Position = 0;
        using var reader = new StreamReader(body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    private sealed class RecordingToolingReader :
        IMiniBusInboxToolingReader,
        IMiniBusOutboxToolingReader,
        IMiniBusSagaToolingReader,
        IMiniBusTimelineToolingReader
    {
        private readonly IReadOnlyList<MiniBusInboxRecord> _inbox;
        private readonly IReadOnlyList<MiniBusOutboxRecord> _outbox;
        private readonly IReadOnlyList<MiniBusSagaRecord> _sagas;
        private readonly MiniBusMessageTimeline _timeline;

        public RecordingToolingReader(
            IReadOnlyList<MiniBusInboxRecord>? inbox = null,
            IReadOnlyList<MiniBusOutboxRecord>? outbox = null,
            IReadOnlyList<MiniBusSagaRecord>? sagas = null,
            MiniBusMessageTimeline? timeline = null)
        {
            _inbox = inbox ?? Array.Empty<MiniBusInboxRecord>();
            _outbox = outbox ?? Array.Empty<MiniBusOutboxRecord>();
            _sagas = sagas ?? Array.Empty<MiniBusSagaRecord>();
            _timeline = timeline ?? new MiniBusMessageTimeline(
                new MiniBusTimelineQuery { MessageId = "message-1" },
                Array.Empty<MiniBusTimelineFragment>(),
                Array.Empty<MiniBusTimelineSourceAvailability>());
        }

        public MiniBusToolingQueryFilter? LastInboxFilter { get; private set; }

        public MiniBusToolingQueryFilter? LastOutboxFilter { get; private set; }

        public Task<MiniBusToolingQueryResult<MiniBusInboxRecord>> ListAsync(
            MiniBusToolingQueryFilter filter,
            CancellationToken cancellationToken = default)
        {
            LastInboxFilter = filter;
            return Task.FromResult(MiniBusToolingQueryResult<MiniBusInboxRecord>.Success(_inbox));
        }

        Task<MiniBusToolingQueryResult<MiniBusOutboxRecord>> IMiniBusOutboxToolingReader.ListAsync(
            MiniBusToolingQueryFilter filter,
            CancellationToken cancellationToken)
        {
            LastOutboxFilter = filter;
            return Task.FromResult(MiniBusToolingQueryResult<MiniBusOutboxRecord>.Success(_outbox));
        }

        Task<MiniBusToolingQueryResult<MiniBusSagaRecord>> IMiniBusSagaToolingReader.ListAsync(
            MiniBusToolingQueryFilter filter,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(MiniBusToolingQueryResult<MiniBusSagaRecord>.Success(_sagas));
        }

        public Task<MiniBusMessageTimeline> ReadAsync(
            MiniBusTimelineQuery query,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_timeline);
        }
    }
}
