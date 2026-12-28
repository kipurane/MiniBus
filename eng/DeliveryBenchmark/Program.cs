using Azure.Messaging.ServiceBus;
using Microsoft.Data.SqlClient;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.Persistence.Sql;

var sql = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("MINIBUS_ISOLATED_SQL"));
var broker = Environment.GetEnvironmentVariable("MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING");
if (!sql.DataSource.StartsWith("127.0.0.1,", StringComparison.Ordinal) ||
    broker is null || !broker.StartsWith("Endpoint=sb://localhost:", StringComparison.Ordinal) ||
    !broker.Contains("UseDevelopmentEmulator=true", StringComparison.Ordinal))
{
    throw new InvalidOperationException("Run through eng/benchmark_delivery.py with isolated dependencies.");
}

var adminConnection = sql.ConnectionString;
sql.InitialCatalog = "DeliveryBenchmark";
var producer = new MiniBusSqlPersistenceOptions
{
    ConnectionFactory = () => new SqlConnection(sql.ConnectionString),
    OutboxInitialRetryDelay = TimeSpan.FromSeconds(1)
};
await using var client = new ServiceBusClient(broker);
if (args is ["--worker", var role])
{
    await new RecoveryWorker(producer, client).RunAsync(role);
    return;
}

await using (var admin = new SqlConnection(adminConnection))
{
    await admin.OpenAsync();
    await using var create = new SqlCommand("CREATE DATABASE DeliveryBenchmark", admin);
    await create.ExecuteNonQueryAsync();
}
await using (var connection = new SqlConnection(sql.ConnectionString))
{
    await connection.OpenAsync();
    foreach (var script in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema"), "*.sql").Order())
    {
        await using var command = new SqlCommand(await File.ReadAllTextAsync(script), connection);
        await command.ExecuteNonQueryAsync();
    }
}

if (args is ["--correctness"])
{
    await new RecoveryChecks(sql.ConnectionString, client).RunAsync();
    return;
}

await using var sender = new AzureServiceBusSender(client);
await using var receiver = client.CreateReceiver(Workload.Queue);
foreach (var durable in new[] { false, true })
{
    await RunAsync(Load.Warmup, 1, false, durable);
}

var cases = from load in new[] { Load.Steady, Load.Burst, Load.Fault }
            from workers in new[] { 1, 4 }
            from shared in new[] { false, true }
            from durable in new[] { false, true }
            select (load, workers, shared, durable);
foreach (var (load, workers, shared, durable) in cases)
{
    // Let the emulator replenish its namespace quota between bursts.
    await Task.Delay(TimeSpan.FromSeconds(4));
    Console.WriteLine(await RunAsync(load, workers, shared, durable));
}

async Task<string> RunAsync(Load load, int workers, bool shared, bool durable)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var workload = new Workload(load, workers, shared, durable);
    return await workload.RunAsync(producer, sender, receiver, deadline.Token);
}
