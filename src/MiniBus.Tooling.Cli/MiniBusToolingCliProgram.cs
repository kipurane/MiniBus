using System.Text.Json;
using MiniBus.Tooling.AzureServiceBus;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;

namespace MiniBus.Tooling.Cli;

public static class MiniBusToolingCliProgram
{
    public static Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default,
        Func<string, string?>? getSetting = null) =>
        RunAsync(args, output, error, cancellationToken, getSetting, null, null);

    public static Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        Func<string, string?>? getSetting,
        Func<string, IMiniBusBrokerInventoryReader>? createInventory,
        Func<string, IMiniBusDeadLetterReader>? createPeekReader)
    {
        var parsed = MiniBusToolingCliParser.Parse(args);

        if (parsed.HelpRequested)
        {
            output.WriteLine(MiniBusToolingCliHelp.Text);
            return Task.FromResult(0);
        }

        if (string.Equals(parsed.Arguments.FirstOrDefault(), "broker", StringComparison.OrdinalIgnoreCase))
        {
            return MiniBusBrokerCli.RunAsync(parsed, output, error, cancellationToken,
                getSetting, createInventory, createPeekReader);
        }

        if (parsed.Options.ContainsKey("connection-string"))
        {
            error.WriteLine("Use MINIBUS_TOOLING_SQL_CONNECTION_STRING instead of command-line credentials.");
            return Task.FromResult(1);
        }

        if (string.Equals(parsed.Arguments.FirstOrDefault(), "diagnostics", StringComparison.OrdinalIgnoreCase))
        {
            return MiniBusDiagnosticsCli.RunAsync(parsed, output, error, cancellationToken);
        }

        if (string.Equals(parsed.Arguments.FirstOrDefault(), "doctor", StringComparison.OrdinalIgnoreCase))
        {
            return MiniBusDoctor.RunAsync(parsed, output, error, getSetting ?? Environment.GetEnvironmentVariable,
                cancellationToken);
        }

        if (string.Equals(parsed.Arguments.FirstOrDefault(), "health", StringComparison.OrdinalIgnoreCase))
        {
            return HealthAsync(parsed, output, error, getSetting ?? Environment.GetEnvironmentVariable,
                createInventory, cancellationToken);
        }

        var connectionString = (getSetting ?? Environment.GetEnvironmentVariable)("MINIBUS_TOOLING_SQL_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            error.WriteLine("Set MINIBUS_TOOLING_SQL_CONNECTION_STRING for SQL commands.");
            return Task.FromResult(1);
        }

        const string leaseSetting = "MINIBUS_TOOLING_OUTBOX_CLAIM_LEASE_SECONDS";
        var lease = (getSetting ?? Environment.GetEnvironmentVariable)(leaseSetting);
        int? leaseSeconds = null;
        if (!string.IsNullOrWhiteSpace(lease))
        {
            if (!int.TryParse(lease, out var seconds) || seconds <= 0)
            {
                error.WriteLine($"Set {leaseSetting} to a positive integer or omit it.");
                return Task.FromResult(1);
            }

            leaseSeconds = seconds;
        }

        if (parsed.Options.TryGetValue("schema", out var schema) && string.IsNullOrWhiteSpace(schema))
        {
            error.WriteLine("Expected a non-empty SQL schema name.");
            return Task.FromResult(1);
        }

        var sqlOptions = new MiniBusSqlToolingOptions
        {
            ConnectionString = connectionString,
            OutboxClaimLeaseSeconds = leaseSeconds,
            SchemaName = schema ?? "MiniBus"
        };
        var sqlReader = new SqlMiniBusToolingReader(sqlOptions);
        var app = new MiniBusToolingCliApplication(
            sqlReader,
            sqlReader,
            sqlReader,
            sqlReader,
            new UnsupportedOutboxDrainAction(
                "Standalone CLI drain requires an application-configured SqlMiniBusOutboxDispatcher and transport dispatcher."));

        return app.RunAsync(parsed, output, error, cancellationToken);
    }

    private static async Task<int> HealthAsync(MiniBusToolingCliParsedCommand command,
        TextWriter output, TextWriter error, Func<string, string?> setting,
        Func<string, IMiniBusBrokerInventoryReader>? createInventory, CancellationToken token)
    {
        if (command.Arguments.Count != 1 || command.DuplicateOptions.Count != 0
            || command.Options.Any(option => string.IsNullOrWhiteSpace(option.Value)
                || option.Key.ToLowerInvariant() is not ("format" or "schema"))
            || !string.Equals(command.Options.GetValueOrDefault("format", "json"), "json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("Usage: minibus health [--format json] [--schema MiniBus]".AsMemory(), token).ConfigureAwait(false);
            return 1;
        }

        var sql = setting("MINIBUS_TOOLING_SQL_CONNECTION_STRING");
        var broker = setting(MiniBusBrokerCli.ManagementSetting);
        var health = await MiniBusHealth.ReadAsync(
            async ct => string.IsNullOrWhiteSpace(sql) ? null : await new SqlMiniBusToolingReader(new MiniBusSqlToolingOptions
            {
                ConnectionString = sql,
                SchemaName = command.Options.GetValueOrDefault("schema") ?? "MiniBus"
            }).ReadHealthAsync(ct).ConfigureAwait(false),
            () => string.IsNullOrWhiteSpace(broker) ? null
                : createInventory?.Invoke(broker) ?? new AzureServiceBusInventoryReader(broker),
            setting("MINIBUS_TOOLING_PROCESSING_FILE"), token).ConfigureAwait(false);
        var json = JsonSerializer.Serialize(health, JsonSerializerOptions.Web);
        await output.WriteLineAsync(json.AsMemory(), token).ConfigureAwait(false);
        return 0;
    }

    private sealed class UnsupportedOutboxDrainAction : IMiniBusOutboxDrainAction
    {
        private readonly string _reason;

        public UnsupportedOutboxDrainAction(string reason)
        {
            _reason = reason;
        }

        public Task<MiniBusOutboxDrainResult> DrainAsync(
            MiniBusOutboxDrainRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(MiniBusOutboxDrainResult.Unsupported(_reason));
        }
    }
}
