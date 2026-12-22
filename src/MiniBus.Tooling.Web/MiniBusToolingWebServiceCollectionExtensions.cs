using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniBus.Tooling.AzureServiceBus;
using MiniBus.Tooling.Core;
using MiniBus.Tooling.Sql;

namespace MiniBus.Tooling.Web;

public static class MiniBusToolingWebServiceCollectionExtensions
{
    public static IServiceCollection AddMiniBusToolingWeb(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var management = configuration["MiniBus:Tooling:ServiceBus:ManagementConnectionString"];
        if (!string.IsNullOrWhiteSpace(management))
        {
            services.TryAddSingleton<IMiniBusBrokerInventoryReader>(_ => new AzureServiceBusInventoryReader(management));
        }

        var broker = configuration["MiniBus:Tooling:ServiceBus:ConnectionString"];
        if (!string.IsNullOrWhiteSpace(broker))
        {
            services.TryAddSingleton<IMiniBusDeadLetterReader>(_ => new AzureServiceBusDeadLetterReader(broker));
        }

        var options = new MiniBusToolingWebOptions();
        configuration.GetSection("MiniBus:Tooling:Sql").Bind(options);

        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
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
