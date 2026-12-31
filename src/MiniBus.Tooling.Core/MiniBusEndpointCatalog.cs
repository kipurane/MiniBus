using System.Text.Json;
using System.Text.Json.Serialization;
using MiniBus.Core.Discovery;

namespace MiniBus.Tooling.Core;

public sealed record MiniBusLogicalEndpoint(
    string Environment, string Endpoint, int ReplicaCount, MiniBusEndpointDeclaration[] Variants)
{
    public bool HasConflict => Variants.Length > 1;
}

public static class MiniBusEndpointCatalog
{
    private sealed record Document(int Version, MiniBusEndpointDeclaration[] Replicas);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static string Export(IEnumerable<MiniBusEndpointDeclaration> replicas)
    {
        ArgumentNullException.ThrowIfNull(replicas);
        return JsonSerializer.Serialize(new Document(1, replicas.Select(Normalize).ToArray()), Json);
    }

    public static MiniBusLogicalEndpoint[] Load(string json)
    {
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(json, Json);
        }
        catch (JsonException)
        {
            throw InvalidCatalog();
        }

        if (document is not { Version: 1, Replicas: not null }) throw InvalidCatalog();
        return document.Replicas.Select(Normalize)
            .GroupBy(item => (item.Environment, item.Endpoint))
            .Select(group => new MiniBusLogicalEndpoint(group.Key.Environment, group.Key.Endpoint, group.Count(),
                group.DistinctBy(item => JsonSerializer.Serialize(item, Json)).ToArray()))
            .OrderBy(item => item.Environment, StringComparer.Ordinal)
            .ThenBy(item => item.Endpoint, StringComparer.Ordinal)
            .ToArray();
    }

    private static MiniBusEndpointDeclaration Normalize(MiniBusEndpointDeclaration item)
    {
        if (item is null || !Label(item.Environment) || !Label(item.Endpoint)
            || item.Persistence is not ("Disabled" or "InboxOnly" or "InboxAndOutbox")
            || (item.Persistence == "InboxAndOutbox" ? !ValidDispatcher(item.Dispatcher) : item.Dispatcher is not null)
            || item.Inputs is null || item.Inputs.Any(input => input is null || !Label(input.Identity)
                || !Label(input.Destination) || (input.Subscription is not null && !Label(input.Subscription)))
            || item.Handlers is null || item.Handlers.Any(handler => handler is null
                || !Label(handler.Identity) || !Label(handler.Handler))
            || item.Routes is null || item.Routes.Any(route => route is null || !Label(route.Identity)
                || route.Operation is not ("send" or "publish" or "schedule" or "retry") || !Label(route.Destination)))
            throw InvalidCatalog();

        return item with
        {
            Inputs = Ordered(item.Inputs),
            Handlers = Ordered(item.Handlers),
            Routes = Ordered(item.Routes)
        };
    }

    private static T[] Ordered<T>(T[] items) =>
        items.OrderBy(item => JsonSerializer.Serialize(item, Json), StringComparer.Ordinal).ToArray();

    private static bool ValidDispatcher(EndpointDispatcher? dispatcher) => dispatcher switch
    {
        { Kind: "hosted", Name: null } => true,
        { Kind: "external", Name: { } name } => Label(name, spaces: true)
            && !name.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith("SharedAccessSignature ", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private static bool Label(string? value, bool spaces = false) =>
        value is { Length: > 0 and <= 256 } && value.Trim() == value
        && value.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+' or '/' || (spaces && c == ' '));

    private static InvalidDataException InvalidCatalog() => new("Invalid or unsupported MiniBus endpoint catalog.");
}
