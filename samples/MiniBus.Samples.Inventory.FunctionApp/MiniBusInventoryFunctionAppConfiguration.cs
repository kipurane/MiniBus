using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureServiceBus.Recoverability;
using MiniBus.Core.Handlers;
using MiniBus.Core.Serialization;
using MiniBus.Samples.Contracts.Inventory;
using MiniBus.Samples.Contracts;
using MiniBus.Samples.Inventory.FunctionApp.Handlers;

namespace MiniBus.Samples.Inventory.FunctionApp;

public static class MiniBusInventoryFunctionAppConfiguration
{
    public static IServiceCollection AddInventoryMiniBus(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddMiniBusAzureFunctions(options =>
        {
            options.EndpointName = "Inventory";
            SampleMessageIdentities.Configure(options.MessageIdentities);
            options.Recoverability.ImmediateRetries = 3;
            options.Recoverability.DelayedRetries.Clear();
            options.Recoverability.DeadLetterAfterRetriesExhausted = true;
        });

        // Inventory does not dispatch outgoing work or schedule delayed retries in this first endpoint-boundary slice.
        services.RemoveAll<IAzureServiceBusDelayedRetryScheduler>();

        services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
        var sql = configuration["InventoryReservationsSql"];
        if (configuration["ShowcaseSession"]?.StartsWith("minibus-check-", StringComparison.Ordinal) == true)
        {
            if (sql is not null)
            {
                throw new InvalidOperationException("Showcase sessions cannot use InventoryReservationsSql.");
            }

            services.AddSingleton(new ShowcaseReservation(configuration["ShowcaseSql"]
                ?? throw new InvalidOperationException("Missing showcase database.")));
        }
        else if (sql is not null)
        {
            services.AddSingleton(new SqlInventoryReservations(sql, configuration["InventoryReservationsSchema"] ?? "dbo"));
        }

        services.AddSingleton<InventoryReservationLog>();
        services.AddTransient<IHandleMessages<ReserveInventory>, ReserveInventoryHandler>();

        _ = InventorySampleServiceBusConnection.GetConnectionString(configuration);

        return services;
    }
}
