using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Hosting;
using MiniBus.Core.Contracts;
using MiniBus.Core.Sagas;
using MiniBus.Persistence.Sql;

namespace MiniBus.HostedDelivery;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        if (args is ["--measure", ..])
        {
            var scenario = Scenario.Parse(Environment.GetEnvironmentVariable("BenchmarkConsent"), args);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await Driver.RunAsync(scenario, timeout.Token);
            return;
        }
        Settings.Validate();
        await FunctionsApplication.CreateBuilder(args).Build().RunAsync();
    }
}

internal static class Settings
{
    public static string Read(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"Missing {name}.");

    public static void Validate(string? plan = null)
    {
        var sql = new SqlConnectionStringBuilder(Read("BenchmarkSql"));
        Scenario.ValidateTarget(plan, Read("BenchmarkBus"), sql.InitialCatalog, Read("BenchmarkQueue"));
        if (Read("BenchmarkConsent") != "isolated")
        {
            throw new InvalidOperationException("Set BenchmarkConsent only for isolated resources.");
        }
    }

    public static MiniBusSqlPersistenceOptions Options(string? endpoint = null) => new()
    {
        ConnectionFactory = () => new SqlConnection(Read("BenchmarkSql")),
        DispatcherEndpointName = endpoint,
        OutboxInitialRetryDelay = TimeSpan.FromSeconds(1)
    };
}

internal sealed record Delivery(Guid Run, int Item, bool Shared, int DelayMs, bool Blob, string Payload) : ICommand
{
    public string Key => Shared ? Run.ToString("N") : $"{Run:N}-{Item}";
}

internal sealed class Counter : ISagaData
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CorrelationId { get; set; } = "";
    public bool IsCompleted { get; set; }
    public int Effects { get; set; }
}
