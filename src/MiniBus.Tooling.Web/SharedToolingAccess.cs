using System.Security.Claims;

namespace MiniBus.Tooling.Web;

public interface IMiniBusToolingAudit
{
    Task RecordAsync(MiniBusToolingAccess access, CancellationToken cancellationToken);
}

public sealed record MiniBusToolingAccess(
    DateTimeOffset Timestamp, string Actor, string Environment, string Endpoint, string Role, string Operation);

internal enum ToolingRole { Viewer, Operator, Administrator }

internal sealed record SharedRead(string Operation, ToolingRole Minimum = ToolingRole.Viewer);

internal sealed record SharedToolingAccess(
    string Environment, string Endpoint, ToolingRole Role, string Actor, string? Entity, string? Topic)
{
    internal static SharedToolingAccess? Resolve(HttpContext http, IConfigurationSection settings, string? catalogEndpoint = null)
    {
        var endpoint = catalogEndpoint ?? settings["Endpoint"];
        var environment = settings["Environment"];
        if (!http.Request.IsHttps || string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(environment)
            || http.User.Identity is not ClaimsIdentity { IsAuthenticated: true } identity)
            return null;

        var actor = identity.FindFirst("oid")?.Value ?? identity.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(actor)) return null;

        foreach (var role in Enum.GetValues<ToolingRole>().Reverse())
        {
            if (identity.HasClaim(identity.RoleClaimType, $"MiniBus.{role}.{endpoint}"))
                return new(environment, endpoint, role, actor, settings["Entity"], settings["Topic"]);
        }

        return null;
    }

    internal bool AllowsDestination(IQueryCollection query) =>
        !string.IsNullOrWhiteSpace(Entity) && (Topic is null
            ? query["queue"].ToString() == Entity && !query.ContainsKey("topic") && !query.ContainsKey("subscription")
            : query["topic"].ToString() == Topic && query["subscription"].ToString() == Entity && !query.ContainsKey("queue"));
}
