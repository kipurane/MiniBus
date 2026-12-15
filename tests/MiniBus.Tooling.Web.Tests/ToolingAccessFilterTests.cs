using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using MiniBus.Tooling.Web;
using Microsoft.Extensions.Configuration;

namespace MiniBus.Tooling.Web.Tests;

public sealed class ToolingAccessFilterTests
{
    [Theory]
    [InlineData("127.0.0.1", "localhost", false, false, null, 200)]
    [InlineData("::1", "[::1]", false, false, 500, 200)]
    [InlineData("127.0.0.1", "localhost", false, false, 501, 400)]
    [InlineData("127.0.0.1", "localhost", false, false, 0, 400)]
    [InlineData("127.0.0.1", "external.example", false, false, null, 403)]
    [InlineData("127.0.0.1", "localhost", true, false, null, 403)]
    [InlineData("192.0.2.1", "localhost", false, false, null, 403)]
    [InlineData("192.0.2.1", "shared.example", false, true, null, 200)]
    public async Task Filter_ChecksAccessAndLimitsBeforeReading(
        string ip, string host, bool forwarded, bool authorized, int? limit, int expected)
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        http.Request.Host = new HostString(host);
        http.Request.IsHttps = true;
        if (forwarded) http.Request.Headers["X-Forwarded-For"] = "192.0.2.1";
        if (authorized)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Role, "MiniBus.Operator")], "test"));
        }

        var context = EndpointFilterInvocationContext.Create(http, new MiniBusToolingQueryParameters { Limit = limit });
        var settings = new ConfigurationManager();
        var filter = new ToolingAccessFilter(settings);
        static ValueTask<object?> Next(EndpointFilterInvocationContext _) => ValueTask.FromResult<object?>(Results.Ok());
        var secureDefault = await filter.InvokeAsync(context, Next);
        Assert.Equal(authorized ? 200 : 403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(secureDefault).StatusCode);
        settings["MiniBus:Tooling:AllowLocalAccess"] = "true";
        var result = await filter.InvokeAsync(context, Next);
        Assert.Equal(expected, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
    }
}
