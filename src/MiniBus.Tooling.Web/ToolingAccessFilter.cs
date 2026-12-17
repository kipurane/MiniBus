using System.Net;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Web;

public sealed class ToolingAccessFilter(IConfiguration configuration) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var request = http.Request;
        var local = configuration.GetValue<bool>("MiniBus:Tooling:AllowLocalAccess")
            && http.Connection.RemoteIpAddress is { } address
            && IPAddress.IsLoopback(address)
            && (request.Host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || request.Host.Host is "127.0.0.1" or "[::1]")
            && !request.Headers.Keys.Any(key => key.Equals("Forwarded", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase));

        if (!local && !(request.IsHttps && http.User.Identity?.IsAuthenticated == true
            && http.User.IsInRole("MiniBus.Operator")))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (context.Arguments.OfType<MiniBusToolingQueryParameters>().SingleOrDefault() is { } parameters)
        {
            var validation = MiniBusToolingQueryFilter.ValidateTimeWindowAndLimit(
                parameters.From, parameters.To, parameters.Limit);
            if (!validation.IsValid)
            {
                return Results.Problem(validation.Error, statusCode: StatusCodes.Status400BadRequest);
            }
        }

        http.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}
