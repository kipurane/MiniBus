using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.Samples.Contracts.Inventory;

namespace MiniBus.Samples.Inventory.FunctionApp;

public static class Program
{
    public static void Main(string[] args)
    {
        var builder = FunctionsApplication.CreateBuilder(args);

        ConfigureServices(builder.Services, builder.Configuration);

        builder.Build().Run();
    }

    public static IServiceCollection ConfigureServices(
        IServiceCollection services,
        IConfiguration configuration)
    {
        SampleProcessingHealth.Register(services, configuration["MINIBUS_SAMPLE_PROCESSING_DIRECTORY"], "Inventory");
        return services.AddInventoryMiniBus(configuration)
            .AddMiniBusEndpointValidation(endpoint =>
            {
                endpoint.IncludeTriggersFrom<InventoryInputFunction>();
                endpoint.Queue<ReserveInventory>(InventoryTopology.InputQueue, "inventory.reserve");
            });
    }
}
