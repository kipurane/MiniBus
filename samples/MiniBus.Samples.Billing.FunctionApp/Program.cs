using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.Samples.Contracts.Billing;

namespace MiniBus.Samples.Billing.FunctionApp;

public static class Program
{
    public static async Task Main(string[] args)
    {
        if (BillingSampleSeeder.IsSeedCommand(args))
        {
            var seed = await BillingSampleSeeder
                .SendCreateInvoiceAsync(BillingSampleServiceBusConnection.GetSeedConnectionString())
                .ConfigureAwait(false);

            Console.WriteLine(
                $"Seeded CreateInvoice '{seed.InvoiceId}' for customer '{seed.CustomerId}' " +
                $"with Service Bus message '{seed.MessageId}'.");
            return;
        }

        if (BillingSampleSqlSchemaApplier.IsApplySchemaCommand(args))
        {
            var schemaScripts = await BillingSampleSqlSchemaApplier
                .ApplyAsync(BillingSampleSqlPersistence.GetCommandConnectionString())
                .ConfigureAwait(false);

            Console.WriteLine(
                $"Applied {schemaScripts} MiniBus SQL schema scripts " +
                $"for the Billing reference workflow.");
            return;
        }

        if (BillingSampleOutboxDrainer.IsDrainCommand(args))
        {
            var dispatched = await BillingSampleOutboxDrainer
                .DispatchPendingAsync()
                .ConfigureAwait(false);

            Console.WriteLine(
                $"Dispatched {dispatched} pending Billing outbox operations.");
            return;
        }

        var builder = FunctionsApplication.CreateBuilder(args);

        ConfigureServices(builder.Services, builder.Configuration);

        builder.Build().Run();
    }

    public static IServiceCollection ConfigureServices(
        IServiceCollection services,
        IConfiguration configuration)
    {
        SampleProcessingHealth.Register(services, configuration["MINIBUS_SAMPLE_PROCESSING_DIRECTORY"], "Billing");
        return services.AddBillingMiniBus(configuration)
            .AddMiniBusEndpointValidation(endpoint =>
            {
                endpoint.IncludeTriggersFromAssemblyOf<BillingSeedResult>();
                endpoint.Queue<CreateInvoice>(BillingTopology.InputQueue, "billing.create-invoice");
                endpoint.Queue<InvoicePaymentTimeout>(BillingTopology.TimeoutsQueue, "billing.invoice-payment-timeout");
                endpoint.Subscription<InvoiceCreated>(BillingTopology.EventsTopic, BillingTopology.BillingSubscription, "billing.invoice-created");
                endpoint.RetryQueue<InvoiceCreated>(BillingTopology.InputQueue);
                if (BillingSampleSqlPersistence.IsEnabled(configuration))
                {
                    endpoint.ExternalOutboxOwner = "Billing timer or manual drain";
                }
            });
    }
}
