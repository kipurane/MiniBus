using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace MiniBus.Tooling.Web.Tests;

internal static class LocalToolingRequest
{
    internal static async Task<(int Status, string Body)> GetAsync(WebApplication app, string query,
        CancellationToken token = default, string path = "/api/tooling/dead-letters")
    {
        var route = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(endpoint => endpoint.RoutePattern.RawText == path);
        var http = new DefaultHttpContext { RequestServices = app.Services, RequestAborted = token };
        http.SetEndpoint(route);
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        http.Request.Host = new HostString("localhost");
        http.Request.Method = HttpMethods.Get;
        http.Request.QueryString = new QueryString(query);
        using var stream = new MemoryStream();
        http.Response.Body = stream;
        await route.RequestDelegate!(http);
        Assert.Equal("no-store", http.Response.Headers.CacheControl.ToString());
        return (http.Response.StatusCode, System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }
}
