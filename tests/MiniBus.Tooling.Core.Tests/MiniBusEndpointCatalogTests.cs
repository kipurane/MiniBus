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
}
