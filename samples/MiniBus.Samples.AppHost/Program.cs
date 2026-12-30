using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPIRE_CONTAINER_RUNTIME")))
{
    Environment.SetEnvironmentVariable("ASPIRE_CONTAINER_RUNTIME", "podman");
}

var verification = Environment.GetEnvironmentVariable("MiniBusVerification");
var builder = verification is null
    ? DistributedApplication.CreateBuilder(args)
    : DistributedApplication.CreateBuilder(new DistributedApplicationOptions
    {
        Args = args,
        ProjectDirectory = Environment.GetEnvironmentVariable("MiniBusVerificationDirectory")
    });

var acceptEula = GetEulaAcceptance(builder.Configuration);
var lifetime = verification is null && !string.IsNullOrWhiteSpace(builder.Configuration["Parameters:mssql-sa-password"]) ? ContainerLifetime.Persistent : ContainerLifetime.Session;
var ports = new LocalPorts(builder.Configuration);
ports.ConfigureConnections();

var readerPassword = "Mb2!" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
builder.Configuration["Parameters:reader-password"] = readerPassword;
builder.Configuration["Parameters:reader-sql"] = new System.Data.Common.DbConnectionStringBuilder
{
    ["Server"] = $"127.0.0.1,{ports.Sql}",
    ["Database"] = "master",
    ["User Id"] = "MiniBusLocalReader",
    ["Password"] = readerPassword,
    ["TrustServerCertificate"] = true
}.ConnectionString;
var readerSecret = builder.AddParameter("reader-password", secret: true);
var readerSql = builder.AddParameter("reader-sql", secret: true);
var mssqlSaPassword = builder.AddParameter("mssql-sa-password", secret: true);
var serviceBusConnection = builder.AddParameter("servicebus-connection-string", secret: true);
var billingSql = builder.AddParameter("billing-sql", secret: true);
var billingSqlSchema = builder.AddParameter("billing-sql-schema");
var functionsStorage = builder.AddParameter("functions-storage-connection-string", secret: true);
var outboxDispatchSchedule = builder.AddParameter("billing-outbox-dispatch-schedule");
var outboxDispatchMaxBatches = builder.AddParameter("billing-outbox-dispatch-max-batches");

var billingFunctionAppDirectory = Path.GetFullPath(Path.Combine(
    verification is null ? builder.AppHostDirectory : Directory.GetCurrentDirectory(),
    "../MiniBus.Samples.Billing.FunctionApp"));

var sql = builder.AddContainer(AppHostResourceNames.Sql, "mcr.microsoft.com/mssql/server", "2022-latest")
    .WithContainerName(verification is null ? "minibus-aspire-billing-servicebus-emulator-sql" : $"{verification}-servicebus-emulator-sql")
    .WithLifetime(lifetime)
    .WithContainerRuntimeArgs("--platform", "linux/amd64")
    .WithEnvironment("ACCEPT_EULA", acceptEula)
    .WithEnvironment("MSSQL_SA_PASSWORD", mssqlSaPassword)
    .WithEndpoint(targetPort: 1433, port: ports.Sql, scheme: "tcp", name: "sql", isExternal: true, isProxied: false);

var functionsStorageContainer = builder.AddContainer(AppHostResourceNames.FunctionsStorage, "mcr.microsoft.com/azure-storage/azurite", "3.35.0")
    .WithContainerName(verification is null ? "minibus-aspire-billing-functions-storage" : $"{verification}-functions-storage")
    .WithLifetime(lifetime)
    .WithEndpoint(targetPort: 10000, port: ports.Blob, scheme: "http", name: "blob", isExternal: true, isProxied: false)
    .WithEndpoint(targetPort: 10001, port: ports.Queue, scheme: "http", name: "queue", isExternal: true, isProxied: false)
    .WithEndpoint(targetPort: 10002, port: ports.Table, scheme: "http", name: "table", isExternal: true, isProxied: false);

var serviceBusEmulator = builder.AddContainer(AppHostResourceNames.ServiceBusEmulator, "mcr.microsoft.com/azure-messaging/servicebus-emulator", "latest")
    .WithContainerName(verification is null ? "minibus-aspire-billing-servicebus-emulator" : $"{verification}-servicebus-emulator")
    .WithLifetime(lifetime)
    .WithBindMount(Path.Combine(billingFunctionAppDirectory, "servicebus-emulator/Config.json"), "/ServiceBus_Emulator/ConfigFiles/Config.json", isReadOnly: true)
    .WithEnvironment("ACCEPT_EULA", acceptEula)
    .WithEnvironment("EMULATOR_HTTP_PORT", "5300")
    .WithEnvironment("MSSQL_SA_PASSWORD", mssqlSaPassword)
    .WithEnvironment("SQL_SERVER", AppHostResourceNames.Sql)
    .WithEndpoint(targetPort: 5672, port: ports.Amqp, scheme: "tcp", name: "amqp", isExternal: true, isProxied: false)
    .WithEndpoint(targetPort: 5300, port: ports.EmulatorHttp, scheme: "http", name: "http", isExternal: true, isProxied: false)
    .WaitForStart(sql);

var billingFunctionAppDll = Path.Combine(
    billingFunctionAppDirectory,
    "bin/Debug/net10.0/MiniBus.Samples.Billing.FunctionApp.dll");

var billingSqlSchemaApplier = builder
    .AddExecutable(
        AppHostResourceNames.BillingSqlSchema,
        "dotnet",
        billingFunctionAppDirectory,
        billingFunctionAppDll,
        "--apply-sql-schema")
    .WithEnvironment("BillingSql", billingSql)
    .WithEnvironment("BillingSqlSchema", billingSqlSchema)
    .WithEnvironment("MiniBusLocalReaderPassword", readerSecret)
    .WaitForStart(sql);

builder.AddProject<Projects.MiniBus_Samples_Billing_FunctionApp>(AppHostResourceNames.BillingFunctionApp)
    .WithArgs("--port", ports.Billing.ToString())
    .WithEnvironment("AzureWebJobsStorage", functionsStorage)
    .WithEnvironment("FUNCTIONS_WORKER_RUNTIME", "dotnet-isolated")
    .WithEnvironment("ServiceBus", serviceBusConnection)
    .WithEnvironment("BillingSqlEnabled", "true")
    .WithEnvironment("BillingSql", billingSql)
    .WithEnvironment("BillingSqlSchema", billingSqlSchema)
    .WaitForCompletion(billingSqlSchemaApplier)
    .WaitForStart(serviceBusEmulator)
    .WaitForStart(functionsStorageContainer);

var inventory = builder.AddProject<Projects.MiniBus_Samples_Inventory_FunctionApp>(AppHostResourceNames.InventoryFunctionApp)
    .WithArgs("--port", ports.Inventory.ToString())
    .WithEnvironment("AzureWebJobsStorage", functionsStorage)
    .WithEnvironment("FUNCTIONS_WORKER_RUNTIME", "dotnet-isolated")
    .WithEnvironment("ServiceBus", serviceBusConnection)
    .WaitForStart(serviceBusEmulator)
    .WaitForStart(functionsStorageContainer);

builder.AddProject<Projects.MiniBus_Samples_Billing_OutboxDispatcher_FunctionApp>(AppHostResourceNames.BillingOutboxDispatcher)
    .WithArgs("--port", ports.Dispatcher.ToString())
    .WithEnvironment("AzureWebJobsStorage", functionsStorage)
    .WithEnvironment("FUNCTIONS_WORKER_RUNTIME", "dotnet-isolated")
    .WithEnvironment("ServiceBus", serviceBusConnection)
    .WithEnvironment("BillingSqlEnabled", "true")
    .WithEnvironment("BillingSql", billingSql)
    .WithEnvironment("BillingSqlSchema", billingSqlSchema)
    .WithEnvironment("BillingOutboxDispatchSchedule", outboxDispatchSchedule)
    .WithEnvironment("BillingOutboxDispatchMaxBatches", outboxDispatchMaxBatches)
    .WaitForCompletion(billingSqlSchemaApplier)
    .WaitForStart(serviceBusEmulator)
    .WaitForStart(functionsStorageContainer);

var tooling = builder.AddProject<Projects.MiniBus_Tooling_Web>(AppHostResourceNames.ToolingWeb)
    .WithEnvironment("MiniBus__Tooling__AllowLocalAccess", "true")
    .WithEnvironment("MiniBus__Tooling__Sql__ConnectionString", readerSql)
    .WithEnvironment("MiniBus__Tooling__Sql__SchemaName", billingSqlSchema)
    .WaitForCompletion(billingSqlSchemaApplier)
    .WaitForStart(sql);

if (verification is not null)
{
    if (Environment.GetEnvironmentVariable("ShowcaseDirectory") is { } directory)
    {
        inventory.WithEnvironment("ShowcaseSession", verification)
            .WithEnvironment("ShowcaseSql", billingSql)
            .WaitForCompletion(billingSqlSchemaApplier);
        builder.AddProject<Projects.MiniBus_Samples_Showcase>("showcase")
            .WithEnvironment("ShowcaseDirectory", directory)
            .WithEnvironment("ShowcaseSql", billingSql)
            .WithEnvironment("ShowcasePort", builder.Configuration["Ports:Showcase"]!)
            .WithEnvironment("ToolingPort", builder.Configuration["Ports:Tooling"]!)
            .WithEnvironment("AmqpPort", ports.Amqp.ToString())
            .WithEnvironment("ManagementPort", ports.EmulatorHttp.ToString())
            .WaitForCompletion(billingSqlSchemaApplier);
    }

    // A cold SQL container can be running before it accepts logins. The emulator
    // creates its topology against this same server before announcing readiness.
    billingSqlSchemaApplier.OnBeforeResourceStarted(async (_, context, token) =>
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        await foreach (var line in WatchAsync(context.Services, AppHostResourceNames.ServiceBusEmulator, limit.Token))
        {
            if (line.Contains("Emulator Service is Successfully Up!", StringComparison.Ordinal))
            {
                Console.WriteLine("MINIBUS_TOPOLOGY");
                return;
            }
        }

        throw new InvalidOperationException("Emulator exited before schema setup.");
    });
    tooling.WithEnvironment("ASPNETCORE_URLS", $"http://127.0.0.1:{builder.Configuration["Ports:Tooling"]}");
}

var app = builder.Build();
if (verification is null)
{
    app.Run();
}
else
{
    using var cancellation = new CancellationTokenSource();
    var observer = ObserveInventoryAsync(app.Services, cancellation.Token);
    await app.RunAsync();
    cancellation.Cancel();
    await observer;
}

static async IAsyncEnumerable<string> WatchAsync(
    IServiceProvider services, string name, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
{
    var notifications = services.GetRequiredService<ResourceNotificationService>();
    var logs = services.GetRequiredService<ResourceLoggerService>();
    await foreach (var update in notifications.WatchAsync(token))
    {
        if (update.Resource.Name != name || update.Snapshot.State?.Text != "Running")
        {
            continue;
        }

        await foreach (var batch in logs.WatchAsync(update.ResourceId).WithCancellation(token))
        {
            foreach (var line in batch)
            {
                yield return line.Content;
            }
        }

        yield break;
    }
}

static async Task ObserveInventoryAsync(IServiceProvider services, CancellationToken token)
{
    try
    {
        await foreach (var line in WatchAsync(services, AppHostResourceNames.InventoryFunctionApp, token))
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                line, @"Reserved 1 of sample-sku for invoice (invoice-[a-f0-9]{32}),");
            if (match.Success)
            {
                Console.WriteLine($"MINIBUS_RESERVED {match.Groups[1].Value}");
            }
        }
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested)
    {
    }
}

static string GetEulaAcceptance(IConfiguration configuration)
{
    var value = configuration["ACCEPT_EULA"]
        ?? configuration["Parameters:accept-eula"]
        ?? "N";

    if (!string.Equals(value, "Y", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "MiniBus local orchestration starts SQL Server and the Azure Service Bus emulator. " +
            "Accept their local development EULAs by starting the AppHost with ACCEPT_EULA=Y " +
            "or --Parameters:accept-eula=Y.");
    }

    return "Y";
}

internal static class AppHostResourceNames
{
    public const string BillingFunctionApp = "billing-functionapp";
    public const string InventoryFunctionApp = "inventory-functionapp";
    public const string BillingOutboxDispatcher = "billing-outbox-dispatcher";
    public const string ToolingWeb = "minibus-tooling-web";

    public const string BillingSqlSchema = "billing-sql-schema-apply";
    public const string ServiceBusEmulator = "servicebus-emulator";
    public const string Sql = "sql";
    public const string FunctionsStorage = "functions-storage";
}
