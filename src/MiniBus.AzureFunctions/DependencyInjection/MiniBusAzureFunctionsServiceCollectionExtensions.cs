using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.Recoverability;
using MiniBus.Core.Handlers;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Sagas;

namespace MiniBus.AzureFunctions.DependencyInjection;

public static class MiniBusAzureFunctionsServiceCollectionExtensions
{
    public static IServiceCollection AddMiniBusEndpointValidation(
        this IServiceCollection services,
        Action<MiniBusEndpointValidationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new MiniBusEndpointValidationOptions();
        configure(options);
        services.AddSingleton(options);
        services.AddHostedService<MiniBusEndpointValidator>();
        return services;
    }

    public static IServiceCollection AddMiniBusAzureFunctions(
        this IServiceCollection services,
        Action<MiniBusProcessorOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new MiniBusProcessorOptions();
        configureOptions?.Invoke(options);
        options.GetPersistenceMode();

        services.AddSingleton(options);
        services.RemoveAll<MiniBus.Core.Identity.MiniBusMessageIdentityRegistry>();
        services.AddSingleton(options.MessageIdentities);
        services.AddSingleton<MessageHandlerInvoker>();
        services.AddSingleton<RecoverabilityDecisionMaker>();
        services.TryAddSingleton<ISagaPersistence, UnconfiguredSagaPersistence>();
        services.AddSingleton<IAzureServiceBusDelayedRetryScheduler, AzureServiceBusDelayedRetryScheduler>();
        services.AddSingleton(serviceProvider => new MiniBusProcessor(
            serviceProvider.GetRequiredService<MiniBus.Core.Serialization.IMessageSerializer>(),
            serviceProvider.GetRequiredService<MessageHandlerInvoker>(),
            serviceProvider,
            serviceProvider.GetRequiredService<MiniBusProcessorOptions>(),
            serviceProvider.GetRequiredService<RecoverabilityDecisionMaker>(),
            serviceProvider.GetService<SagaInvoker>()));

        return services;
    }
}
