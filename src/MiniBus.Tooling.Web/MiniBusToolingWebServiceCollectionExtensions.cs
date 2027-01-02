using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniBus.Tooling.AzureServiceBus;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;

namespace MiniBus.Tooling.Web;

internal sealed record CatalogBindings(string? SqlEnvironment, string? SagaOwner, string? BrokerEnvironment);

public static class MiniBusToolingWebServiceCollectionExtensions
{
    public static IServiceCollection AddMiniBusToolingWeb(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var management = configuration["MiniBus:Tooling:ServiceBus:ManagementConnectionString"];
        var broker = configuration["MiniBus:Tooling:ServiceBus:ConnectionString"];
        var fqdn = configuration["MiniBus:Tooling:ServiceBus:FullyQualifiedNamespace"];
        if (!string.IsNullOrWhiteSpace(fqdn))
        {
            if (!string.IsNullOrWhiteSpace(management) || !string.IsNullOrWhiteSpace(broker))
                throw new InvalidOperationException("Choose managed identity or Service Bus connection strings.");

            var credential = new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);
            services.AddKeyedSingleton<ServiceBusClient>("MiniBus.Tooling", (_, _) => new ServiceBusClient(fqdn, credential));
            services.TryAddSingleton<IMiniBusDeadLetterReader>(provider =>
                new AzureServiceBusDeadLetterReader(provider.GetRequiredKeyedService<ServiceBusClient>("MiniBus.Tooling")));
            services.TryAddSingleton<IMiniBusBrokerInventoryReader>(_ =>
                new AzureServiceBusInventoryReader(new ServiceBusAdministrationClient(fqdn, credential)));
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(management))
                services.TryAddSingleton<IMiniBusBrokerInventoryReader>(_ => new AzureServiceBusInventoryReader(management));
            if (!string.IsNullOrWhiteSpace(broker))
                services.TryAddSingleton<IMiniBusDeadLetterReader>(_ => new AzureServiceBusDeadLetterReader(broker));
        }

        services.AddSingleton(provider => DeadLetterInvestigation.ResolveDepthSource(provider, broker, management));

        var options = new MiniBusToolingWebOptions();
        configuration.GetSection("MiniBus:Tooling:Sql").Bind(options);

        var sqlConfigured = !string.IsNullOrWhiteSpace(options.ConnectionString);
        var listenConfigured = !string.IsNullOrWhiteSpace(broker) || !string.IsNullOrWhiteSpace(fqdn);
        services.AddSingleton(new CatalogBindings(
            sqlConfigured ? configuration["MiniBus:Tooling:Sql:CatalogEnvironment"] : null,
            sqlConfigured ? configuration["MiniBus:Tooling:Sql:ExclusiveSagaOwner"] : null,
            listenConfigured ? configuration["MiniBus:Tooling:ServiceBus:CatalogEnvironment"] : null));

        if (sqlConfigured)
        {
            services.TryAddSingleton(_ =>
                new SqlMiniBusToolingReader(new MiniBusSqlToolingOptions
                {
                    ConnectionString = options.ConnectionString,
                    IsUiAvailable = true,
                    OutboxClaimLeaseSeconds = options.OutboxClaimLeaseSeconds,
                    SchemaName = string.IsNullOrWhiteSpace(options.SchemaName)
                        ? "MiniBus"
                        : options.SchemaName
                }));
            services.TryAddSingleton<IMiniBusInboxToolingReader>(
                provider => provider.GetRequiredService<SqlMiniBusToolingReader>());
            services.TryAddSingleton<IMiniBusOutboxToolingReader>(
                provider => provider.GetRequiredService<SqlMiniBusToolingReader>());
            services.TryAddSingleton<IMiniBusSagaToolingReader>(
                provider => provider.GetRequiredService<SqlMiniBusToolingReader>());
            services.TryAddSingleton<IMiniBusTimelineToolingReader>(
                provider => provider.GetRequiredService<SqlMiniBusToolingReader>());
            return services;
        }

        services.TryAddSingleton<UnsupportedMiniBusToolingReader>();
        services.TryAddSingleton<IMiniBusInboxToolingReader>(
            provider => provider.GetRequiredService<UnsupportedMiniBusToolingReader>());
        services.TryAddSingleton<IMiniBusOutboxToolingReader>(
            provider => provider.GetRequiredService<UnsupportedMiniBusToolingReader>());
        services.TryAddSingleton<IMiniBusSagaToolingReader>(
            provider => provider.GetRequiredService<UnsupportedMiniBusToolingReader>());
        services.TryAddSingleton<IMiniBusTimelineToolingReader>(
            provider => provider.GetRequiredService<UnsupportedMiniBusToolingReader>());

        return services;
    }
}
