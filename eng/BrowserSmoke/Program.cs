using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

const string Emulator = "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";
var queue = $"minibus-browser-{Guid.NewGuid():N}";
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    deadline.Cancel();
});
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    deadline.Cancel();
};

try
{
    await VerifyAsync(args.Single(), queue, deadline.Token);
    return 0;
}
catch (OperationCanceledException) when (deadline.IsCancellationRequested)
{
    Console.Error.WriteLine("Browser verification cancelled or timed out.");
    return 1;
}
catch (Exception error)
{
    Console.Error.WriteLine($"Browser verification failed ({error.GetType().Name}): {error.Message}");
    return 1;
}

static async Task VerifyAsync(string directory, string queue, CancellationToken token)
{
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chrome" });
    await CheckHostAsync(directory, browser, queue, null, token);
    Console.WriteLine("Verified missing broker configuration.");

    var admin = new ServiceBusAdministrationClient(Emulator.Replace("localhost;", "localhost:5300;"));
    // Let creation finish on cancellation so ownership is known before cleanup.
    token.ThrowIfCancellationRequested();
    using var creation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await admin.CreateQueueAsync(new CreateQueueOptions(queue) { AutoDeleteOnIdle = TimeSpan.FromMinutes(10) }, creation.Token);
    try
    {
        Console.WriteLine($"Created {queue}.");
        await using var client = new ServiceBusClient(Emulator);
        await SeedAsync(client, queue, token);
        await CheckHostAsync(directory, browser, queue, client, token);
        Console.WriteLine("Verified bounded repeated peeks, correlation highlighting and independent receipt.");
    }
    finally
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await admin.DeleteQueueAsync(queue, cleanup.Token);
        if ((await admin.QueueExistsAsync(queue, cleanup.Token)).Value)
        {
            throw new InvalidOperationException("Temporary queue still exists.");
        }
        Console.WriteLine($"Removed {queue}.");
    }
}

static async Task SeedAsync(ServiceBusClient client, string queue, CancellationToken token)
{
    await using var sender = client.CreateSender(queue);
    await using var receiver = client.CreateReceiver(queue);
    foreach (var id in new[] { "first", "second" })
    {
        var message = new ServiceBusMessage("private payload")
        {
            MessageId = id,
            CorrelationId = id == "first" ? "Order" : "order",
            Subject = "Reservation"
        };
        message.ApplicationProperties["private"] = "private value";
        await sender.SendMessageAsync(message, token);
        var received = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(10), token)
            ?? throw new InvalidOperationException("Timed out seeding the emulator.");
        await receiver.DeadLetterMessageAsync(received, "private reason", cancellationToken: token);
    }
}

static async Task VerifyReceiptAsync(ServiceBusClient client, string queue, CancellationToken token)
{
    await using var receiver = client.CreateReceiver(queue, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
    foreach (var id in new[] { "first", "second" })
    {
        var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(5), token);
        if (message?.MessageId != id || message.Body.ToString() != "private payload")
        {
            throw new InvalidOperationException("Expected both original dead letters to remain available.");
        }
    }
}

static async Task CheckHostAsync(
    string directory, IBrowser browser, string queue, ServiceBusClient? client, CancellationToken token)
{
    var start = new ProcessStartInfo("dotnet", "MiniBus.Tooling.Web.dll --urls http://127.0.0.1:0")
    {
        WorkingDirectory = directory,
        RedirectStandardOutput = true,
        UseShellExecute = false
    };
    start.Environment.Clear();
    foreach (var key in new[] { "PATH", "HOME", "DOTNET_ROOT", "TMPDIR" })
    {
        start.Environment[key] = Environment.GetEnvironmentVariable(key);
    }
    start.Environment["MiniBus__Tooling__AllowLocalAccess"] = "true";
    if (client != null)
    {
        start.Environment["MiniBus__Tooling__ServiceBus__ConnectionString"] = Emulator;
    }

    var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    using var host = new Process { StartInfo = start, EnableRaisingEvents = true };
    host.OutputDataReceived += (_, e) =>
    {
        const string prefix = "Now listening on: ";
        if (e.Data?.Trim().StartsWith(prefix + "http://127.0.0.1:", StringComparison.Ordinal) == true)
        {
            listening.TrySetResult(e.Data.Trim()[prefix.Length..]);
        }
    };
    host.Exited += (_, _) => listening.TrySetException(new InvalidOperationException("Web host exited before readiness."));
    host.Start();
    try
    {
        host.BeginOutputReadLine();
        var url = await listening.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(15000);
        await InspectAsync(page, url, queue, client != null).WaitAsync(token);
        if (client != null)
        {
            // Closing a receiver during host shutdown could release a lock and hide a regression.
            await VerifyReceiptAsync(client, queue, token);
        }
    }
    finally
    {
        if (!host.HasExited)
        {
            host.Kill();
        }
        await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }
}

static async Task InspectAsync(IPage page, string url, string queue, bool enabled)
{
    await page.GotoAsync(url);
    await page.GetByLabel("Correlation id").FillAsync("Order");
    await page.GetByRole(AriaRole.Button, new() { Name = "Timeline" }).ClickAsync();
    await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Timeline" })).ToBeVisibleAsync();
    await page.GetByLabel("Queue name").FillAsync(queue);
    var peek = page.GetByRole(AriaRole.Button, new() { Name = "Peek" });
    if (!enabled)
    {
        await peek.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("Service Bus inspection is not configured");
        return;
    }

    var rows = page.GetByRole(AriaRole.Region, new() { Name = "Dead-letter sample" }).GetByRole(AriaRole.Article);
    string[] fields = ["correlationId", "enqueuedUtc", "messageId", "messageIdentity", "sequenceNumber"];
    string? first = null;
    foreach (var limit in new[] { 1, 1, 2 })
    {
        await page.GetByLabel("Limit").FillAsync(limit.ToString());
        var response = await page.RunAndWaitForResponseAsync(() => peek.ClickAsync(),
            r => new Uri(r.Url).AbsolutePath == "/api/tooling/dead-letters");
        using var json = JsonDocument.Parse(await response.BodyAsync());
        var report = json.RootElement;
        var items = report.GetProperty("messages");
        var groups = report.GetProperty("groups");
        if (!response.Ok || items.GetArrayLength() != limit ||
            items[0].GetProperty("messageId").GetString() != "first" ||
            items.EnumerateArray().Any(item => !item.EnumerateObject().Select(p => p.Name)
                .Order(StringComparer.Ordinal).SequenceEqual(fields)) ||
            groups.GetArrayLength() != 1 || groups[0].GetProperty("count").GetInt32() != limit ||
            report.GetRawText().Contains("private") || (first != null && first != items[0].GetRawText()))
        {
            throw new InvalidOperationException("Unexpected dead-letter metadata or sample size.");
        }
        first = items[0].GetRawText();
        await Expect(page.GetByText("Failure groups")).ToBeVisibleAsync();
        await Expect(rows).ToHaveCountAsync(limit);
        await Expect(rows.First).ToContainTextAsync("Correlation match");
        await Expect(rows.First).ToContainTextAsync("first");
    }
    await Expect(rows.Last).ToContainTextAsync("second");
    await Expect(rows.Last).Not.ToContainTextAsync("Correlation match");
}
