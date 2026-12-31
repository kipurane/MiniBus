using System.Text.Json;
using System.Text.Json.Serialization;
using MiniBus.Core.Discovery;

namespace MiniBus.Tooling.Core;

public sealed record MiniBusEndpointMetadata(
    string Environment, string Endpoint, string? Context = null, string? Description = null,
    string? Owner = null, string[]? Tags = null);

public sealed record MiniBusLogicalEndpoint(
    string Environment, string Endpoint, int ReplicaCount, MiniBusEndpointDeclaration[] Variants)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MiniBusEndpointMetadata? Metadata { get; init; }

    public bool HasConflict => Variants.Length > 1;
}

public static class MiniBusEndpointCatalog
{
    private sealed record Document(int Version, MiniBusEndpointDeclaration[] Replicas,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MiniBusEndpointMetadata[]? Metadata = null);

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

    public static string Export(IEnumerable<MiniBusEndpointDeclaration> replicas, IEnumerable<MiniBusEndpointMetadata> metadata)
    {
        ArgumentNullException.ThrowIfNull(replicas);
        ArgumentNullException.ThrowIfNull(metadata);
        var document = new Document(2, replicas.Select(Normalize).ToArray(), metadata.ToArray());
        IndexMetadata(document);
        return JsonSerializer.Serialize(document, Json);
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

        if (document is not { Replicas: not null }) throw InvalidCatalog();
        var replicas = document.Replicas.Select(Normalize).ToArray();
        var metadata = IndexMetadata(document);
        return replicas
            .GroupBy(item => (item.Environment, item.Endpoint))
            .Select(group => new MiniBusLogicalEndpoint(group.Key.Environment, group.Key.Endpoint, group.Count(),
                group.DistinctBy(item => JsonSerializer.Serialize(item, Json)).ToArray())
            {
                Metadata = metadata.GetValueOrDefault(group.Key)
            })
            .OrderBy(item => item.Environment, StringComparer.Ordinal)
            .ThenBy(item => item.Endpoint, StringComparer.Ordinal)
            .ToArray();
    }

    private static Dictionary<(string, string), MiniBusEndpointMetadata> IndexMetadata(Document document)
    {
        var index = new Dictionary<(string, string), MiniBusEndpointMetadata>();
        if (document is { Version: 1, Metadata: null }) return index;
        if (document is not { Version: 2, Metadata: not null }) throw InvalidCatalog();

        var targets = document.Replicas.Select(item => (item.Environment, item.Endpoint)).ToHashSet();
        foreach (var item in document.Metadata)
        {
            if (item is null || !targets.Contains((item.Environment, item.Endpoint))
                || (item.Context is not null && !PublicLabel(item.Context))
                || (item.Description is not null && !PublicLabel(item.Description))
                || (item.Owner is not null && !PublicLabel(item.Owner))
                || (item.Tags is not null && item.Tags.Any(tag => !PublicLabel(tag)))
                || !index.TryAdd((item.Environment, item.Endpoint), item))
                throw InvalidCatalog();
        }

        return index;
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
        { Kind: "external", Name: { } name } => PublicLabel(name),
        _ => false
    };

    private static bool PublicLabel(string? value) =>
        Label(value, spaces: true)
        && !value!.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        && !value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
        && !value.StartsWith("SharedAccessSignature ", StringComparison.OrdinalIgnoreCase);

    private static bool Label(string? value, bool spaces = false) =>
        value is { Length: > 0 and <= 256 } && value.Trim() == value
        && value.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+' or '/' || (spaces && c == ' '));

    private static InvalidDataException InvalidCatalog() => new("Invalid or unsupported MiniBus endpoint catalog.");
}
