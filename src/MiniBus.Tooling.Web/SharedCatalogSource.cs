using MiniBus.Core.Discovery;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Web;

internal sealed record SharedCatalogSource(SharedToolingAccess Grant, IConfigurationSection Settings)
{
    internal static IReadOnlyList<SharedCatalogSource>? For(HttpContext http) =>
        http.Items[typeof(SharedCatalogSource)] as IReadOnlyList<SharedCatalogSource>;

    internal static async Task<IResult> ReadAsync(IReadOnlyList<SharedCatalogSource> sources, CancellationToken token)
    {
        var entries = new SortedDictionary<string, MiniBusLogicalEndpoint>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            var path = source.Settings["File"];
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new InvalidDataException();

            var catalog = MiniBusEndpointCatalog.Load(await File.ReadAllTextAsync(path, token));
            if (catalog is not [var entry] || entry.Environment != source.Grant.Environment
                || entry.Endpoint != source.Grant.Endpoint || !entries.TryAdd(entry.Endpoint, entry))
                throw new InvalidDataException();
        }

        // Never serialize declarations. Even an authorized replica's raw route,
        // dispatcher name or description could identify a hidden participant.
        var declarations = entries.Values.Where(entry => !entry.HasConflict).Select(entry => entry.Variants[0]).ToArray();
        var inputs = declarations.SelectMany(target => target.Inputs.Select(input =>
            (input.Identity, input.Destination, Topic: input.Subscription != null, target.Endpoint)))
            .ToLookup(input => (input.Identity, input.Destination, input.Topic));

        var edges = from source in declarations
                    from route in source.Routes
                    let topic = IsTopic(source, route)
                    where topic.HasValue
                    from target in inputs[(route.Identity, route.Destination, topic.GetValueOrDefault())]
                    select new { Source = source.Endpoint, Target = target.Endpoint, route.Operation };
        return Results.Ok(new
        {
            Environment = sources[0].Grant.Environment,
            Endpoints = entries.Keys,
            Edges = edges.Distinct().OrderBy(edge => edge.Source, StringComparer.Ordinal)
                .ThenBy(edge => edge.Target, StringComparer.Ordinal).ThenBy(edge => edge.Operation, StringComparer.Ordinal)
        });
    }

    private static bool? IsTopic(MiniBusEndpointDeclaration source, EndpointRoute route)
    {
        if (route.Operation != "schedule") return route.Operation == "publish";
        var mappings = source.Routes.Where(other => other.Identity == route.Identity && other.Destination == route.Destination);
        var sends = mappings.Any(other => other.Operation == "send");
        var publishes = mappings.Any(other => other.Operation == "publish");
        return sends == publishes ? null : publishes;
    }
}
