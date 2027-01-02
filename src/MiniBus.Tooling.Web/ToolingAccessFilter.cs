using System.Net;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Web;

public sealed class ToolingAccessFilter(IConfiguration configuration) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var request = http.Request;
        http.Response.Headers.CacheControl = "no-store";
        var shared = configuration.GetSection("MiniBus:Tooling:Shared");
        var local = !shared.Exists() && configuration.GetValue<bool>("MiniBus:Tooling:AllowLocalAccess")
            && http.Connection.RemoteIpAddress is { } address
            && IPAddress.IsLoopback(address)
            && (request.Host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || request.Host.Host is "127.0.0.1" or "[::1]")
            && !request.Headers.Keys.Any(key => key.Equals("Forwarded", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase));

        var parameters = context.Arguments.OfType<MiniBusToolingQueryParameters>().SingleOrDefault();
        if (!local)
        {
            var read = http.GetEndpoint()?.Metadata.GetMetadata<SharedRead>();
            var scope = SharedToolingAccess.Resolve(http, shared);
            if (scope is null || read is null || scope.Role < read.Minimum
                || (parameters?.Endpoint is { } endpoint && endpoint != scope.Endpoint)
                || (read.Operation == "Peek" && !scope.AllowsDestination(request.Query)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var sources = new List<SharedCatalogSource>();
            if (read.Operation is "Session" or "Catalog")
            {
                foreach (var item in shared.GetSection("Catalog").GetChildren())
                {
                    if (item["Endpoint"] is { } name && SharedToolingAccess.Resolve(http, shared, name) is { } grant)
                        sources.Add(new(grant, item));
                }
                if (read.Operation == "Catalog" && (sources.Count == 0 || request.Query.Count != 0))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);

                http.Items[typeof(SharedCatalogSource)] = sources;
            }

            var audit = http.RequestServices.GetService<IMiniBusToolingAudit>();
            if (audit is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            try
            {
                IEnumerable<SharedToolingAccess> grants = read.Operation == "Catalog"
                    ? sources.Select(source => source.Grant) : [scope];
                foreach (var grant in grants)
                {
                    await audit.RecordAsync(new(DateTimeOffset.UtcNow, grant.Actor, grant.Environment,
                        grant.Endpoint, grant.Role.ToString(), read.Operation), http.RequestAborted);
                }
            }
            catch (Exception) when (!http.RequestAborted.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            http.Items[typeof(SharedToolingAccess)] = scope;
            if (parameters != null) parameters.SharedEndpoint = scope.Endpoint;
        }

        if (parameters != null)
        {
            var validation = MiniBusToolingQueryFilter.ValidateTimeWindowAndLimit(
                parameters.From, parameters.To, parameters.Limit);
            if (!validation.IsValid)
            {
                return Results.Problem(validation.Error, statusCode: StatusCodes.Status400BadRequest);
            }
        }

        return await next(context);
    }
}
