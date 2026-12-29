using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;

namespace MiniBus.Samples.Billing.FunctionApp;

public static class BillingSampleServiceBusConnection
{
    internal static ServiceBusClient CreateClient(IConfiguration configuration)
    {
        var connection = configuration[BillingTopology.ServiceBusConnectionSetting];
        var host = configuration[$"{BillingTopology.ServiceBusConnectionSetting}:fullyQualifiedNamespace"];
        if (string.IsNullOrWhiteSpace(connection) && !string.IsNullOrWhiteSpace(host))
        {
            return new ServiceBusClient(host, new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned));
        }

        return new ServiceBusClient(RequireConnectionString(connection));
    }

    public static string GetConnectionString(IConfiguration configuration) =>
        RequireConnectionString(configuration[BillingTopology.ServiceBusConnectionSetting]);

    private static string RequireConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Set '{BillingTopology.ServiceBusConnectionSetting}' before the Billing sample sends through Azure Service Bus.");
        }

        return connectionString;
    }

    public static string GetSeedConnectionString()
    {
        return Environment.GetEnvironmentVariable(BillingTopology.ServiceBusConnectionSetting)
               ?? BillingTopology.EmulatorConnectionString;
    }
}
