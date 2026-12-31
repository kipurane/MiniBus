using Xunit;
using MiniBus.Core.Discovery;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Core.Tests;

public sealed class MiniBusEndpointCatalogTests
{
    private static readonly MiniBusEndpointDeclaration Producer = new("dev", "Orders", "Disabled", null, [], [],
        [new("order.create", "send", "orders", false), new("item.reserve", "send", "stock", true)]);

    [Fact]
    public void Load_GroupsExactKeysAndIgnoresOrderButRetainsRouteConflicts()
    {
        var reordered = Producer with { Routes = Producer.Routes.Reverse().ToArray() };
        var replicas = new[] { Producer, reordered, Producer with { Environment = "Dev" }, Producer with { Endpoint = "orders" } };
        var groups = MiniBusEndpointCatalog.Load(MiniBusEndpointCatalog.Export(replicas));
        Assert.Equal(3, groups.Length);
        Assert.All(groups, group => Assert.False(group.HasConflict));
        Assert.Equal(2, groups.Single(x => x.Environment == "dev" && x.Endpoint == "Orders").ReplicaCount);

        var changed = Producer with { Routes = [Producer.Routes[0], Producer.Routes[1] with { Destination = "other" }] };
        var conflict = Assert.Single(MiniBusEndpointCatalog.Load(MiniBusEndpointCatalog.Export([Producer, reordered, changed])));
        Assert.True(conflict.HasConflict);
        Assert.Equal(3, conflict.ReplicaCount);
        Assert.Equal(2, conflict.Variants.Length);
        Assert.Contains(conflict.Variants, variant => variant.Routes.Any(route => route.Destination == "other"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"version":2,"replicas":[]}""")]
    [InlineData("""{"version":1,"replicas":[null]}""")]
    [InlineData("""{"version":1,"replicas":[],"private":"secret"}""")]
    [InlineData("""{"version":1,"version":1,"replicas":[]}""")]
    public void Load_RejectsInvalidDocumentsWithoutEchoingInput(string json)
    {
        Assert.DoesNotContain("private", Assert.Throws<InvalidDataException>(() => MiniBusEndpointCatalog.Load(json)).ToString());
    }

    [Fact]
    public void Load_DistinguishesHostedAndExternalDispatchersWithTheSameLabel()
    {
        var hosted = Producer with { Persistence = "InboxAndOutbox", Dispatcher = new("hosted", null) };
        var external = hosted with { Dispatcher = new("external", "hosted") };
        var group = Assert.Single(MiniBusEndpointCatalog.Load(MiniBusEndpointCatalog.Export([hosted, external])));
        Assert.True(group.HasConflict);
    }

    [Theory]
    [InlineData("Endpoint=sb://private;SharedAccessKey=secret")]
    [InlineData("Bearer private.token")]
    [InlineData("basic private")]
    public void Catalog_RejectsCredentialLabelsOnExportAndLoad(string unsafeLabel)
    {
        var invalid = Producer with { Persistence = "InboxAndOutbox", Dispatcher = new("external", unsafeLabel) };
        Assert.DoesNotContain("private", Assert.Throws<InvalidDataException>(() => MiniBusEndpointCatalog.Export([invalid])).Message);
        var valid = invalid with { Dispatcher = new("external", "timer") };
        var json = MiniBusEndpointCatalog.Export([valid]).Replace("timer", unsafeLabel);
        Assert.DoesNotContain("private", Assert.Throws<InvalidDataException>(() => MiniBusEndpointCatalog.Load(json)).Message);
    }

    [Fact]
    public void Load_MoveOnlyChangesMetadataForTheExactLogicalEndpoint()
    {
        var worker = Producer with { Persistence = "InboxAndOutbox", Dispatcher = new("hosted", null) };
        var replicas = new[] { worker, worker with { Routes = [] }, worker with { Environment = "Dev" },
            worker with { Endpoint = "orders" } };
        var metadata = new MiniBusEndpointMetadata("dev", "Orders", "Sales", "Handles orders", "Order team", ["priority"]);
        var legacy = MiniBusEndpointCatalog.Export(replicas);
        Assert.DoesNotContain("metadata", legacy);
        var expected = MiniBusEndpointCatalog.Load(legacy);
        Assert.All(expected, endpoint => Assert.Null(endpoint.Metadata));

        foreach (var context in new[] { "Sales", "Commerce" })
        {
            var json = MiniBusEndpointCatalog.Export(replicas, [metadata with { Context = context }]);
            var actual = MiniBusEndpointCatalog.Load(json);
            var annotated = Assert.Single(actual, endpoint => endpoint.Metadata is not null);
            Assert.Equal(("dev", "Orders"), (annotated.Environment, annotated.Endpoint));
            Assert.True(annotated.HasConflict);
            Assert.Equal(2, annotated.ReplicaCount);
            Assert.Equal(context, annotated.Metadata!.Context);
            Assert.Equal("Handles orders", annotated.Metadata.Description);
            Assert.Equal("Order team", annotated.Metadata.Owner);
            Assert.Equal("priority", Assert.Single(annotated.Metadata.Tags!));
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(expected),
                System.Text.Json.JsonSerializer.Serialize(actual.Select(endpoint => endpoint with { Metadata = null })));
        }
    }

    [Fact]
    public void Catalog_RejectsAmbiguousUnknownAndUnsafeMetadata()
    {
        var entry = new MiniBusEndpointMetadata("dev", "Orders");
        MiniBusEndpointMetadata[][] invalid =
        [
            [entry, entry], [entry with { Environment = "Dev" }], [entry with { Endpoint = "orders" }],
            [entry with { Owner = "Bearer private" }], [entry with { Context = " " }],
            [entry with { Description = "Password=private" }], [entry with { Tags = ["Basic private"] }],
            [entry with { Tags = [null!] }], [null!]
        ];
        foreach (var items in invalid)
        {
            Assert.DoesNotContain("private", Assert.Throws<InvalidDataException>(() =>
                MiniBusEndpointCatalog.Export([Producer], items)).ToString());
            var json = System.Text.Json.JsonSerializer.Serialize(new { version = 2, replicas = new[] { Producer }, metadata = items },
                System.Text.Json.JsonSerializerOptions.Web);
            Assert.DoesNotContain("private", Assert.Throws<InvalidDataException>(() => MiniBusEndpointCatalog.Load(json)).ToString());
        }
    }
}
