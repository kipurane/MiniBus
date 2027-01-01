using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Web;

namespace MiniBus.Tooling.Web.Tests;

public sealed class QuarantineRiskTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
    private readonly Reader reader = new();

    public void Dispose() => directory.Delete(true);

    [Fact]
    public async Task Preview_AfterAcceptanceAndLostDispatchUpdateSeparatesMixedSubscriberEvidence()
    {
        await using var app = Build(reader, directory.FullName);
        await File.WriteAllTextAsync(Path.Combine(directory.FullName, $"{reader.Id}.json"), """
            {"sender":"Publisher","outgoingMessageId":"Out ",
             "acceptance":{"source":"Broker trace","atUtc":"2026-03-01T10:01:00Z"},
             "receivers":[{"endpoint":"Unavailable"},{"endpoint":"Committed"},
               {"endpoint":"Expired","effect":{"source":"Ledger","atUtc":"2026-03-01T10:03:00Z"}},
               {"endpoint":"WrongId"},{"endpoint":"WrongEndpoint"}]}
            """);
        var result = await Read(app, reader);
        Assert.Equal(200, result.Status);
        Assert.DoesNotContain("private", result.Body);
        var body = JsonSerializer.Deserialize<JsonElement>(result.Body);
        Assert.Equal("Out ", body.GetProperty("outgoingMessageId").GetString());
        var acceptance = body.GetProperty("acceptance");
        Assert.Equal("Broker trace", acceptance.GetProperty("source").GetString());
        Assert.Equal(Reader.Created.AddMinutes(1), acceptance.GetProperty("atUtc").GetDateTimeOffset());
        var receivers = body.GetProperty("receivers").EnumerateArray()
            .ToDictionary(r => r.GetProperty("endpoint").GetString()!);
        Assert.Equal(5, receivers.Count);
        Assert.Equal(Reader.Created.AddMinutes(2), receivers["Committed"].GetProperty("processedUtc").GetDateTimeOffset());
        var effect = receivers["Expired"].GetProperty("effect");
        Assert.Equal("Ledger", effect.GetProperty("source").GetString());
        Assert.Equal(Reader.Created.AddMinutes(3), effect.GetProperty("atUtc").GetDateTimeOffset());
        foreach (var (endpoint, item) in receivers)
        {
            if (endpoint != "Committed") Assert.Equal(JsonValueKind.Null, item.GetProperty("processedUtc").ValueKind);
            if (endpoint != "Expired") Assert.Equal(JsonValueKind.Null, item.GetProperty("effect").ValueKind);
        }
        Assert.Equal(receivers.Keys.Order(), reader.Queries.Select(q => q.EndpointName).Order());
        Assert.All(reader.Queries, q => Assert.Equal("Out ", q.MessageId));
        Assert.Equal(reader.Id, reader.Filter?.OutboxOperationId);
        Assert.Equal("Quarantined", reader.Filter?.Status);
        reader.Status = MiniBusOutboxStatus.Pending;
        Assert.Equal(404, (await Read(app, reader)).Status);
        Assert.Equal(5, reader.Queries.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("""{"sender":"Publisher","outgoingMessageId":"Out","receivers":[{"endpoint":"private"}]}""")]
    [InlineData("""{"sender":"publisher","outgoingMessageId":"Out ","receivers":[{"endpoint":"private"}]}""")]
    public async Task Preview_WithoutMatchingEvidenceDoesNotDiscoverReceivers(string? json)
    {
        await using var app = Build(reader, directory.FullName);
        if (json != null) await File.WriteAllTextAsync(Path.Combine(directory.FullName, $"{reader.Id}.json"), json);
        var result = await Read(app, reader);
        Assert.Equal(200, result.Status);
        Assert.DoesNotContain("private", result.Body);
        var body = JsonSerializer.Deserialize<JsonElement>(result.Body);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("acceptance").ValueKind);
        Assert.Empty(body.GetProperty("receivers").EnumerateArray());
        Assert.Empty(reader.Queries);
    }

    [Fact]
    public async Task Preview_InvalidTimesLeaveIndependentEvidenceVisible()
    {
        await using var app = Build(reader, directory.FullName);
        await File.WriteAllTextAsync(Path.Combine(directory.FullName, $"{reader.Id}.json"), """
            {"sender":"Publisher","outgoingMessageId":"Out ",
             "acceptance":{"source":"Trace","atUtc":"2026-03-01T09:00:00Z"},
             "receivers":[{"endpoint":"Committed","effect":{"source":"Ledger","atUtc":"broken"}},
               {"endpoint":"Future","effect":{"source":"Ledger","atUtc":"2999-01-01T00:00:00Z"}},
               {"endpoint":"NoOffset","effect":{"source":"Ledger","atUtc":"2026-03-02T10:00:00"}}]}
            """);
        var result = await Read(app, reader);
        Assert.Equal(200, result.Status);
        var body = JsonSerializer.Deserialize<JsonElement>(result.Body);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("acceptance").ValueKind);
        var rows = body.GetProperty("receivers");
        Assert.Equal(Reader.Created.AddMinutes(2), rows[0].GetProperty("processedUtc").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("processedUtc").ValueKind);
        Assert.All(rows.EnumerateArray(), row => Assert.Equal(JsonValueKind.Null, row.GetProperty("effect").ValueKind));
    }

    private static Task<(int Status, string Body)> Read(WebApplication app, Reader reader) =>
        LocalToolingRequest.GetAsync(app, $"?operationId={reader.Id}", path: "/api/tooling/quarantine-risk");

    private static WebApplication Build(Reader reader, string path)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["MiniBus:Tooling:AllowLocalAccess"] = "true";
        builder.Configuration["MiniBus:Tooling:QuarantineEvidenceDirectory"] = path;
        builder.Services.AddMiniBusToolingWeb(builder.Configuration);
        builder.Services.AddSingleton<IMiniBusInboxToolingReader>(reader);
        builder.Services.AddSingleton<IMiniBusOutboxToolingReader>(reader);
        var app = builder.Build();
        app.MapMiniBusToolingWebApi();
        return app;
    }

    private sealed class Reader : IMiniBusInboxToolingReader, IMiniBusOutboxToolingReader
    {
        public static readonly DateTimeOffset Created = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        public Guid Id { get; } = Guid.NewGuid();
        public MiniBusOutboxStatus Status { get; set; } = MiniBusOutboxStatus.Quarantined;
        public List<MiniBusToolingQueryFilter> Queries { get; } = [];
        public MiniBusToolingQueryFilter? Filter { get; private set; }

        Task<MiniBusToolingQueryResult<MiniBusOutboxRecord>> IMiniBusOutboxToolingReader.ListAsync(
            MiniBusToolingQueryFilter filter, CancellationToken token)
        {
            Filter = filter;
            var row = new MiniBusOutboxRecord(Id, "Out ", "Publisher", "In", "Publish", "Invoice", null,
                Created, null, null, 2, "private", Status, new Dictionary<string, string>()) { CorrelationId = "order" };
            return Task.FromResult(MiniBusToolingQueryResult<MiniBusOutboxRecord>.Success([row]));
        }

        public Task<MiniBusToolingQueryResult<MiniBusInboxRecord>> ListAsync(
            MiniBusToolingQueryFilter filter, CancellationToken token)
        {
            Queries.Add(filter);
            if (filter.EndpointName == "Unavailable") throw new IOException("private");
            var record = new MiniBusInboxRecord(filter.EndpointName == "WrongEndpoint" ? "private" : filter.EndpointName!,
                filter.EndpointName == "WrongId" ? "Out" : "Out ",
                filter.EndpointName == "Future" ? DateTimeOffset.MaxValue : Created.AddMinutes(2), "private",
                new Dictionary<string, string>());
            return Task.FromResult(MiniBusToolingQueryResult<MiniBusInboxRecord>.Success(
                filter.EndpointName == "Expired" ? [] : [record]));
        }
    }
}
