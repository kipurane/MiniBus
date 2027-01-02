using Microsoft.Extensions.Configuration;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.Tooling.AzureServiceBus;
using MiniBus.Core.Discovery;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;

namespace MiniBus.Tooling.Web.Tests;

public sealed class SharedToolingTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();

    public void Dispose() => directory.Delete(true);

    [Fact]
    public async Task ManagedIdentity_ResolvesReadersWithoutKeys()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["MiniBus:Tooling:ServiceBus:FullyQualifiedNamespace"] = "example.servicebus.windows.net";
        builder.Configuration["MiniBus:Tooling:Sql:ConnectionString"] =
            "Server=example.database.windows.net;Database=MiniBus;Authentication=Active Directory Managed Identity;Encrypt=True";
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        await using var app = builder.Build();
        Assert.IsType<SqlMiniBusToolingReader>(app.Services.GetRequiredService<IMiniBusInboxToolingReader>());
        Assert.IsType<AzureServiceBusDeadLetterReader>(app.Services.GetRequiredService<IMiniBusDeadLetterReader>());
        Assert.IsType<AzureServiceBusInventoryReader>(app.Services.GetRequiredService<IMiniBusBrokerInventoryReader>());
    }

    [Theory]
    [InlineData("inbox")]
    [InlineData("inbox/{messageId}")]
    [InlineData("outbox")]
    [InlineData("outbox/{messageId}")]
    public async Task Viewer_ConstrainsQueryAndRedactsProviderResults(string route)
    {
        var probe = new Probe();
        var result = await ReadAsync(probe, route);
        Assert.Equal(200, result.Status);
        Assert.Contains("visible", result.Body);
        Assert.DoesNotContain("private", result.Body);
        Assert.Equal("Billing", probe.Endpoint);
        Assert.Equal("actor", probe.Access?.Actor);
        Assert.Equal("Production", probe.Access?.Environment);
        Assert.Equal("Viewer", probe.Access?.Role);
    }

    [Theory]
    [InlineData("inbox", "Viewer.Billing", "?endpoint=Other")]
    [InlineData("inbox", "Viewer.Other", "")]
    [InlineData("inbox", "Operator", "")]
    [InlineData("inbox", "Viewer.Billing", "", false)]
    [InlineData("quarantine-risk", "Administrator.Billing", "?operationId=11111111-1111-1111-1111-111111111111")]
    [InlineData("catalog", "Administrator.Billing", "")]
    [InlineData("catalog/activity", "Administrator.Billing", "")]
    [InlineData("health", "Administrator.Billing", "")]
    [InlineData("sagas", "Administrator.Billing", "")]
    [InlineData("timeline/message/{messageId}", "Administrator.Billing", "")]
    [InlineData("export/inbox", "Viewer.Billing", "")]
    [InlineData("export/sagas", "Administrator.Billing", "")]
    [InlineData("export/outbox", "Operator.Billing", "")]
    [InlineData("dead-letters", "Operator.Billing", "?queue=other&groups=true")]
    [InlineData("dead-letters", "Viewer.Billing", "?queue=bills")]
    [InlineData("dead-letters", "Operator.Billing", "?queue=other")]
    [InlineData("dead-letters", "Administrator.Billing", "?topic=other&subscription=bills")]
    public async Task Denied_NeverReads(string route, string role, string query, bool https = true)
    {
        var probe = new Probe();
        Assert.Equal(403, (await ReadAsync(probe, route, role, query, https)).Status);
        Assert.Null(probe.Endpoint);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOrFailedAudit_BlocksRead(bool register)
    {
        var probe = new Probe { Fail = true };
        var result = await ReadAsync(probe, "inbox", register: register);
        Assert.Equal(503, result.Status);
        Assert.DoesNotContain("private", result.Body);
        Assert.Null(probe.Endpoint);
    }

    [Theory]
    [InlineData(null, "?queue=bills", 200)]
    [InlineData("events", "?topic=events&subscription=bills", 200)]
    [InlineData("events", "?topic=other&subscription=bills", 403)]
    [InlineData("events", "?queue=bills", 403)]
    public async Task Operator_PeeksOnlyMappedDestinationAfterAudit(string? topic, string query, int expected)
    {
        var probe = new Probe();
        Assert.Equal(expected, (await ReadAsync(probe, "dead-letters", "Operator.Billing", query, topic: topic)).Status);
        if (expected == 403)
        {
            Assert.Null(probe.Endpoint);
            return;
        }
        Assert.Equal("bills", probe.Endpoint);
        Assert.Equal("Peek", probe.Access?.Operation);
    }

    [Fact]
    public async Task Lists_ForwardPositionAndTypeButExportsOmitCursorAndPrivateFields()
    {
        var probe = new Probe();
        var page = await ReadAsync(probe, "outbox", query: "?cursor=previous&messageType=Invoice");
        Assert.Equal("previous", probe.Filter?.Cursor);
        Assert.Equal("Invoice", probe.Filter?.MessageType);
        Assert.Equal("Billing", probe.Filter?.EndpointName);
        Assert.Equal("next", page.Cursor);
        Assert.Equal("true", page.Truncated);
        Assert.DoesNotContain("private", page.Body);

        var export = await ReadAsync(probe, "export/inbox", "Administrator.Billing", "?messageId=visible");
        Assert.Equal("ExportInbox", probe.Access?.Operation);
        Assert.Equal("visible", probe.Filter?.MessageId);
        Assert.Empty(export.Cursor);
        using var json = JsonDocument.Parse(export.Body);
        Assert.Equal("processedUtc", Assert.Single(Assert.Single(json.RootElement.EnumerateArray()).EnumerateObject()).Name);
    }

    [Fact]
    public async Task Administrator_ExportsOnlySafeColumns()
    {
        var probe = new Probe();
        var result = await ReadAsync(probe, "export/outbox", "Administrator.Billing");
        Assert.Equal(200, result.Status);
        Assert.Equal("ExportOutbox", probe.Access?.Operation);
        using var json = JsonDocument.Parse(result.Body);
        var row = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(["statusName", "createdUtc", "attemptCount", "dispatchedUtc"],
            row.EnumerateObject().Select(field => field.Name));
    }

    [Fact]
    public async Task Session_ReportsScope()
    {
        var result = await ReadAsync(new Probe(), "session");
        Assert.Equal(200, result.Status);
        Assert.DoesNotContain("private-catalog", result.Body);
        Assert.Contains("Production", result.Body);
        Assert.Contains("Billing", result.Body);
        Assert.Contains("\"canPeek\":false", result.Body);
    }

    [Fact]
    public async Task SharedCatalog_AuditsBeforeOpeningOnlyGrantedFilesAndProjectsEdges()
    {
        var billing = Path.Combine(directory.FullName, "billing.json");
        var inventory = Path.Combine(directory.FullName, "inventory.json");
        var probe = new Probe { Catalog = [("Billing", billing), ("Inventory", inventory), ("Secret", "missing")] };
        var session = await ReadAsync(probe, "session");
        Assert.Contains("\"sharedCatalog\":true", session.Body);
        Assert.DoesNotContain("Inventory", session.Body);
        probe.OnAudit = access =>
        {
            if (access.Endpoint != "Inventory") return;
            File.WriteAllText(billing, MiniBusEndpointCatalog.Export([
                new("Production", "Billing", "Disabled", null, [], [], [
                    new("Paid", "publish", "events", false), new("Paid", "schedule", "events", false),
                    new("Secret", "send", "Secret", false)])],
                [new("Production", "Billing", Description: "Secret")]));
            File.WriteAllText(inventory, MiniBusEndpointCatalog.Export([
                new("Production", "Inventory", "Disabled", null, [
                    new("Paid", "events", "Stock", false, false),
                    new("Paid", "events", "Secret", false, false)], [], [])]));
        };

        var result = await ReadAsync(probe, "catalog", extraRoles: ["Operator.Inventory", "Administrator.secret", "Viewer.Other"]);
        Assert.Equal(200, result.Status);
        Assert.Equal(["Session", "Catalog", "Catalog"], probe.Events.Select(item => item.Operation));
        Assert.Equal(["Billing", "Inventory"], probe.Events.Skip(1).Select(item => item.Endpoint));
        Assert.Equal("Operator", probe.Access?.Role);
        Assert.Equal("""{"environment":"Production","endpoints":["Billing","Inventory"],"edges":[{"source":"Billing","target":"Inventory","operation":"publish"},{"source":"Billing","target":"Inventory","operation":"schedule"}]}""", result.Body);

        File.Delete(inventory);
        Assert.Equal("""{"environment":"Production","endpoints":["Billing"],"edges":[]}""",
            (await ReadAsync(probe, "catalog")).Body);
    }

    [Theory]
    [InlineData("Paid", "events", "Stock", "publish")]
    [InlineData("paid", "events", "Stock", null)]
    [InlineData("Paid", "Events", "Stock", null)]
    [InlineData("Paid", "events", null, "send")]
    public async Task SharedCatalog_MatchesExactAddressesAndOmitsAmbiguousSchedules(
        string identity, string destination, string? subscription, string? operation)
    {
        var path = Path.Combine(directory.FullName, "billing.json");
        File.WriteAllText(path, MiniBusEndpointCatalog.Export([
            new("Production", "Billing", "Disabled", null,
                [new(identity, destination, subscription, false, false)], [], [
                    new("Paid", "publish", "events", false), new("Paid", "send", "events", false),
                    new("Paid", "schedule", "events", false)])]));
        var result = await ReadAsync(new Probe { Catalog = [("Billing", path)] }, "catalog");
        Assert.Equal(200, result.Status);
        using var json = JsonDocument.Parse(result.Body);
        var edges = json.RootElement.GetProperty("edges").EnumerateArray();
        if (operation is null) Assert.Empty(edges);
        else Assert.Equal(operation, Assert.Single(edges).GetProperty("operation").GetString());
    }

    [Theory]
    [InlineData("Test", "Billing")]
    [InlineData("Production", "billing")]
    public async Task SharedCatalog_RejectsWrongScope(string environment, string endpoint)
    {
        var path = Path.Combine(directory.FullName, "catalog.json");
        File.WriteAllText(path, MiniBusEndpointCatalog.Export([
            new MiniBusEndpointDeclaration(environment, endpoint, "Disabled", null, [], [], [])]));
        var result = await ReadAsync(new Probe { Catalog = [("Billing", path)] }, "catalog");
        Assert.Equal(503, result.Status);
        Assert.DoesNotContain(endpoint, result.Body);
    }

    [Fact]
    public async Task SharedCatalog_RejectsMixedFilesAndDuplicateSourcesAndWithholdsConflictingEdges()
    {
        var path = Path.Combine(directory.FullName, "billing.json");
        var entry = new MiniBusEndpointDeclaration("Production", "Billing", "Disabled", null,
            [new("Charge", "billing", null, false, false)], [], [new("Charge", "send", "billing", false)]);
        var probe = new Probe { Catalog = [("Billing", path)] };
        File.WriteAllText(path, MiniBusEndpointCatalog.Export([entry, entry with { Endpoint = "Secret" }]));
        var mixed = await ReadAsync(probe, "catalog");
        Assert.Equal(503, mixed.Status);
        Assert.DoesNotContain("Secret", mixed.Body);
        Assert.DoesNotContain("Billing", mixed.Body);

        File.WriteAllText(path, MiniBusEndpointCatalog.Export([entry]));
        var duplicate = new Probe { Catalog = [("Billing", path), ("Billing", path)] };
        Assert.Equal(503, (await ReadAsync(duplicate, "catalog")).Status);

        File.WriteAllText(path, MiniBusEndpointCatalog.Export([entry, entry with { Persistence = "InboxOnly" }]));
        var conflict = await ReadAsync(probe, "catalog");
        Assert.Equal(200, conflict.Status);
        Assert.Equal("""{"environment":"Production","endpoints":["Billing"],"edges":[]}""", conflict.Body);
    }

    [Fact]
    public async Task SharedCatalog_RequiresHostGrantAndEveryAudit()
    {
        var probe = new Probe { Catalog = [("Billing", "missing"), ("Inventory", "missing")] };
        Assert.Equal(403, (await ReadAsync(probe, "catalog", "Viewer.Inventory")).Status);
        Assert.Equal(403, (await ReadAsync(probe, "catalog", query: "?endpoint=Secret")).Status);
        Assert.Equal(503, (await ReadAsync(probe, "catalog", register: false)).Status);
        probe.OnAudit = access => { if (access.Endpoint == "Inventory") throw new IOException(); };
        Assert.Equal(503, (await ReadAsync(probe, "catalog", extraRoles: ["Viewer.Inventory"])).Status);
        Assert.Equal(["Billing", "Inventory"], probe.Events.Select(item => item.Endpoint));
    }

    [Theory]
    [InlineData("export/outbox", "Inventory")]
    [InlineData("export/inbox", "Secret")]
    [InlineData("outbox/{messageId}", "Secret")]
    [InlineData("inbox", "Inventory")]
    public async Task SharedCatalog_DoesNotExpandOperationalAccess(string path, string endpoint)
    {
        var probe = new Probe { Catalog = [("Billing", "missing"), ("Inventory", "missing"), ("Secret", "missing")] };
        Assert.Equal(403, (await ReadAsync(probe, path, "Administrator.Billing", "?endpoint=" + endpoint,
            extraRoles: ["Administrator.Inventory"])).Status);
        Assert.Empty(probe.Events);
        Assert.Null(probe.Filter);
    }

    private static async Task<(int Status, string Body, string Cursor, string Truncated)> ReadAsync(Probe probe, string path,
        string role = "Viewer.Billing", string query = "", bool https = true, bool register = true, string? topic = null,
        string[]? extraRoles = null)
    {
        var builder = WebApplication.CreateBuilder();
        if (path is "catalog" or "catalog/activity") ((IConfigurationBuilder)builder.Configuration).Add(new RejectCatalogRead());
        var shared = builder.Configuration.GetSection("MiniBus:Tooling:Shared");
        for (var i = 0; i < probe.Catalog.Length; i++)
        {
            shared[$"Catalog:{i}:Endpoint"] = probe.Catalog[i].Name;
            shared[$"Catalog:{i}:File"] = probe.Catalog[i].File;
        }
        shared["Endpoint"] = "Billing";
        shared["Environment"] = "Production";
        shared["Entity"] = "bills";
        shared["Topic"] = topic;
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "true";
        if (path == "session")
        {
            builder.Configuration["MiniBus:Tooling:ServiceBus:FullyQualifiedNamespace"] = "example.servicebus.windows.net";
            builder.Configuration["MiniBus:Tooling:ServiceBus:CatalogEnvironment"] = "private-catalog";
        }
        if (register) builder.Services.AddSingleton<IMiniBusToolingAudit>(probe);
        builder.Services.AddSingleton<IMiniBusOutboxToolingReader>(probe);
        builder.Services.AddSingleton<IMiniBusInboxToolingReader>(probe);
        builder.Services.AddSingleton<IMiniBusDeadLetterReader>(probe);
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        await using var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        var route = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(endpoint => endpoint.RoutePattern.RawText == "/api/tooling/" + path);
        var http = new DefaultHttpContext { RequestServices = app.Services };
        http.SetEndpoint(route);
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        http.Request.Host = new HostString("localhost");
        http.Request.Method = "GET";
        http.Request.IsHttps = https;
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("oid", "actor"), new Claim(ClaimTypes.Role, "MiniBus." + role),
             .. (extraRoles ?? []).Select(value => new Claim(ClaimTypes.Role, "MiniBus." + value))], "test"));
        http.Request.QueryString = new QueryString(query);
        http.Request.RouteValues["messageId"] = "visible";
        using var stream = new MemoryStream();
        http.Response.Body = stream;
        await route.RequestDelegate!(http);
        Assert.Equal("no-store", http.Response.Headers.CacheControl.ToString());
        return (http.Response.StatusCode, System.Text.Encoding.UTF8.GetString(stream.ToArray()),
            http.Response.Headers["X-MiniBus-Next-Cursor"].ToString(),
            http.Response.Headers["X-MiniBus-Truncated"].ToString());
    }

    private sealed class RejectCatalogRead : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public override bool TryGet(string key, out string? value)
        {
            Assert.False(key.Equals("MiniBus:Tooling:CatalogFile", StringComparison.OrdinalIgnoreCase));
            Assert.False(key.Equals("MiniBus:Tooling:ActivityFile", StringComparison.OrdinalIgnoreCase));
            return base.TryGet(key, out value);
        }
    }

    private sealed class Probe : IMiniBusToolingAudit, IMiniBusInboxToolingReader, IMiniBusOutboxToolingReader,
        IMiniBusDeadLetterReader
    {
        public MiniBusToolingAccess? Access { get; private set; }
        public string? Endpoint { get; private set; }
        public MiniBusToolingQueryFilter? Filter { get; private set; }
        public (string Name, string File)[] Catalog { get; init; } = [];
        public List<MiniBusToolingAccess> Events { get; } = [];
        public Action<MiniBusToolingAccess>? OnAudit { get; set; }
        public bool Fail { get; init; }

        public Task RecordAsync(MiniBusToolingAccess access, CancellationToken cancellationToken)
        {
            if (Fail) throw new IOException("private");
            Events.Add(access);
            OnAudit?.Invoke(access);
            Access = access;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<MiniBusDeadLetterMessage>> PeekAsync(
            string entityName, string? topic, int limit, CancellationToken cancellationToken)
        {
            Assert.NotNull(Access);
            Endpoint = entityName;
            return Task.FromResult<IReadOnlyList<MiniBusDeadLetterMessage>>([]);
        }

        public Task<MiniBusToolingQueryResult<MiniBusInboxRecord>> ListAsync(
            MiniBusToolingQueryFilter filter, CancellationToken cancellationToken)
        {
            Assert.NotNull(Access);
            Filter = filter;
            Endpoint = filter.EndpointName;
            var row = new MiniBusInboxRecord("Billing", "visible", default, null,
                new Dictionary<string, string> { ["key"] = "private" });
            return Task.FromResult(MiniBusToolingQueryResult<MiniBusInboxRecord>.Success(
                [row with { EndpointName = "billing", CorrelationId = "private" }, row]));
        }

        Task<MiniBusToolingQueryResult<MiniBusOutboxRecord>> IMiniBusOutboxToolingReader.ListAsync(
            MiniBusToolingQueryFilter filter, CancellationToken cancellationToken)
        {
            Assert.NotNull(Access);
            Filter = filter;
            Endpoint = filter.EndpointName;
            var row = new MiniBusOutboxRecord(Guid.Empty, "visible", "Billing", "incoming", "Send", "type",
                null, default, null, null, 2, "private", MiniBusOutboxStatus.Pending,
                new Dictionary<string, string> { ["key"] = "private" });
            return Task.FromResult(MiniBusToolingQueryResult<MiniBusOutboxRecord>.Success(
                [row with { EndpointName = "Billing ", CorrelationId = "private" }, row]) with { NextCursor = "next" });
        }
    }
}
