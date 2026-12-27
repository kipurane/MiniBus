using System.Security.Cryptography;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Data.SqlClient;
using MiniBus.Samples.Billing.FunctionApp;
using MiniBus.Tooling.AzureServiceBus;

static string Setting(string name) => Environment.GetEnvironmentVariable(name)
    ?? throw new InvalidOperationException("Start with eng/showcase.sh.");
static int Port(string name) => int.Parse(Setting(name)) is > 0 and <= 65535 and var port
    ? port : throw new InvalidOperationException("Invalid local port.");
static string Emulator(int port) => BillingTopology.EmulatorConnectionString.Replace("localhost", $"localhost:{port}");
static string Secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

var origin = $"http://127.0.0.1:{Port("ShowcasePort")}";
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpContextAccessor();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls(origin);
var app = builder.Build();
var sql = new SqlConnectionStringBuilder(Setting("ShowcaseSql"));
if (!System.Text.RegularExpressions.Regex.IsMatch(sql.DataSource, @"^(localhost|127\.0\.0\.1),[0-9]+$")
    || sql.FailoverPartner.Length > 0 || sql.InitialCatalog != "master")
    throw new InvalidOperationException("Only local session SQL is supported.");

var directory = Setting("ShowcaseDirectory");
var pinFile = Path.Combine(directory, "presenter");
var session = Secret();
var csrf = Secret();
var amqp = Port("AmqpPort");
var management = Port("ManagementPort");
var tooling = Port("ToolingPort");
var store = new Store(sql.ConnectionString);
var admin = new ServiceBusAdministrationClient(Emulator(management));
await using var client = new ServiceBusClient(Emulator(amqp));
await using var receiver = client.CreateReceiver(BillingTopology.InventoryQueue, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
var context = app.Services.GetRequiredService<IHttpContextAccessor>();
await using var recovery = AzureServiceBusDeadLetterRecovery.ForLocalEmulator(amqp, management,
    new(BillingTopology.InventoryQueue), directory, () => context.HttpContext?.Items["actor"] as string);
var workflow = new Workflow(store, receiver, recovery, directory, Emulator(amqp), tooling);
var gate = new SemaphoreSlim(1);
using (var startup = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
{
    await store.Initialize(startup.Token);
    await admin.GetQueueAsync(BillingTopology.InventoryQueue, startup.Token);
    await receiver.PeekMessageAsync(cancellationToken: startup.Token);
    await File.WriteAllTextAsync(pinFile, Secret(), startup.Token);
}
app.Use(async (http, next) =>
{
    var request = http.Request;
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'";
    if (request.Host.Value != new Uri(origin).Authority ||
        (HttpMethods.IsPost(request.Method) && request.Headers.Origin != origin))
    {
        http.Response.StatusCode = 403;
        return;
    }
    if (!request.Path.StartsWithSegments("/api"))
    {
        await next();
        return;
    }
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
    timeout.CancelAfter(TimeSpan.FromSeconds(25));
    http.RequestAborted = timeout.Token;
    try
    {
        await gate.WaitAsync(timeout.Token);
        try
        {
            if (request.Path != "/api/login")
            {
                if (request.Cookies["presenter"] != session ||
                    (HttpMethods.IsPost(request.Method) && request.Headers["X-Showcase"] != csrf))
                {
                    http.Response.StatusCode = 401;
                    return;
                }
                http.Items["actor"] = "local-presenter";
                http.Response.Headers["X-Showcase"] = csrf;
            }
            await next();
        }
        finally
        {
            gate.Release();
        }
    }
    catch (Exception)
    {
        if (!http.Response.HasStarted)
            await Results.Problem("Evidence unavailable. Check the order and journal before continuing.", statusCode: 503)
                .ExecuteAsync(http);
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/ready", () => Results.Ok(Array.Empty<string>()));
app.MapPost("/api/login", async (HttpContext http, Login login) =>
{
    if (!File.Exists(pinFile) || login.Code != await File.ReadAllTextAsync(pinFile))
        return Results.Unauthorized();
    File.Delete(pinFile);
    http.Response.Cookies.Append("presenter", session, new() { HttpOnly = true, SameSite = SameSiteMode.Strict });
    return Results.Ok();
});
app.MapGet("/api/orders", (CancellationToken token) => workflow.Snapshot(token));
app.MapPost("/api/action", (ActionRequest request, CancellationToken token) => workflow.Act(request, token));
await app.RunAsync();

internal sealed record Login(string Code);
internal sealed record ActionRequest(string Action, int Number, string? Preview, string? Reason, bool Confirmed);
