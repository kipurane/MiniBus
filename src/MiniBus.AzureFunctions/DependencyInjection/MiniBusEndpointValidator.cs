using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.Recoverability;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Identity;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;

namespace MiniBus.AzureFunctions.DependencyInjection;

internal sealed class MiniBusEndpointValidator(
    IServiceProvider root,
    MiniBusProcessorOptions processor,
    MiniBusEndpointValidationOptions endpoint) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(processor.EndpointName) || endpoint.Inputs.Count == 0)
        {
            throw new InvalidOperationException("MiniBus requires an endpoint name and at least one declared trigger.");
        }

        // Resolve the actual singleton graph, including the serializer, before starting consumers.
        root.GetRequiredService<MiniBusProcessor>();
        if (!ReferenceEquals(processor.MessageIdentities, root.GetRequiredService<MiniBusMessageIdentityRegistry>()))
        {
            throw new InvalidOperationException("MiniBus processor and transport must share the message identity registry.");
        }

        await using var scope = root.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var sagas = processor.EnableSagas ? ValidateSagas(services) : null;
        var routes = services.GetService<AzureServiceBusTransportRoutes>();
        foreach (var input in endpoint.Inputs)
        {
            ValidateRoute(input, routes);
        }

        foreach (var contract in endpoint.Inputs.Select(input => input.Contract).Distinct())
        {
            var handlers = services.GetServices(typeof(IHandleMessages<>).MakeGenericType(contract)).ToArray();
            var hasSaga = sagas?.GetDefinitionsForMessage(contract).Count > 0;
            var ignored = endpoint.IgnoredEvents.Contains(contract) && !typeof(ICommand).IsAssignableFrom(contract);
            if (!handlers.Any(handler => handler is not null) && !hasSaga && !ignored)
            {
                throw new InvalidOperationException($"MiniBus endpoint '{processor.EndpointName}' has no consumer for '{contract.FullName}'.");
            }

            if (processor.Recoverability.DelayedRetries.Count > 0)
            {
                var retry = services.GetRequiredService<AzureServiceBusTransportRoutes>().GetDelayedRetryQueue(contract);
                if (!endpoint.Inputs.Any(input => input.Contract == contract && input.Subscription is null
                    && string.Equals(input.Destination, retry, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException($"Delayed retry for '{contract.FullName}' has no local queue trigger for '{retry}'.");
                }

                services.GetRequiredService<IAzureServiceBusDelayedRetryScheduler>();
            }
        }

        await ValidatePersistenceAsync(services, cancellationToken).ConfigureAwait(false);
    }

    private void ValidateRoute(MiniBusEndpointValidationOptions.Input input, AzureServiceBusTransportRoutes? routes)
    {
        var type = input.Contract;
        var identity = processor.MessageIdentities.GetIdentity(type);
        if ((input.Identity is not null && input.Identity != identity) || processor.MessageIdentities.Resolve(identity) != type)
        {
            throw new InvalidOperationException($"Invalid MiniBus identity mapping for '{type.FullName}'. Expected '{input.Identity}', found '{identity}'.");
        }

        if (endpoint.CheckTriggers || input.RequiresSession.HasValue)
        {
            var triggers = endpoint.Triggers.Where(trigger =>
                string.Equals(trigger.QueueName ?? trigger.TopicName, input.Destination, StringComparison.OrdinalIgnoreCase)
                && string.Equals(trigger.SubscriptionName, input.Subscription, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (triggers.Length == 0)
            {
                throw new InvalidOperationException($"No Service Bus trigger matches '{input.Destination}' and subscription '{input.Subscription}' for '{type.FullName}'. Use IncludeTriggersFrom to register listeners.");
            }

            if (triggers.Any(trigger => trigger.IsSessionsEnabled != (input.RequiresSession ?? false)))
            {
                throw new InvalidOperationException($"Session mode mismatch for '{input.Destination}' and subscription '{input.Subscription}'.");
            }
        }

        if (routes is null && input.Retry)
        {
            throw new InvalidOperationException($"Retry queue for '{type.FullName}' requires AzureServiceBusTransportRoutes.");
        }

        if (routes is null)
        {
            return;
        }

        var destination = input.Retry ? routes.GetDelayedRetryQueue(type)
            : input.Subscription is not null ? routes.GetEventTopic(type)
            : typeof(ICommand).IsAssignableFrom(type) ? routes.GetCommandQueue(type)
            : routes.GetScheduledDestination(type);
        if (!string.Equals(destination, input.Destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Trigger for '{type.FullName}' uses '{input.Destination}' but the route targets '{destination}'.");
        }
    }

    private static SagaRegistry ValidateSagas(IServiceProvider services)
    {
        services.GetRequiredService<SagaInvoker>();
        var registry = services.GetRequiredService<SagaRegistry>();
        if (registry.Definitions.Count == 0 || services.GetRequiredService<ISagaPersistence>() is UnconfiguredSagaPersistence)
        {
            throw new InvalidOperationException("MiniBus sagas require registered saga definitions and ISagaPersistence.");
        }

        foreach (var definition in registry.Definitions)
        {
            // SagaInvoker prefers a registered instance and otherwise uses the default constructor.
            services.GetService(definition.SagaType);
            foreach (var type in definition.Rules.Keys)
            {
                if (!typeof(IHandleSagaMessages<>).MakeGenericType(type).IsAssignableFrom(definition.SagaType))
                {
                    throw new InvalidOperationException($"Saga '{definition.SagaType}' has no handler for '{type}'.");
                }
            }
        }

        return registry;
    }

    private async Task ValidatePersistenceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var mode = processor.GetPersistenceMode();
        var factory = mode == PersistenceMode.Disabled ? null : services.GetService<IMiniBusPersistenceSessionFactory>();
        var outbox = factory is not null && mode == PersistenceMode.InboxAndOutbox;
        var hosted = root.GetServices<IHostedService>().OfType<IMiniBusHostedOutboxDispatcher>().Count();
        var external = !string.IsNullOrWhiteSpace(endpoint.ExternalOutboxOwner);
        if (hosted + (external ? 1 : 0) != (outbox ? 1 : 0))
        {
            throw new InvalidOperationException(outbox
                ? "MiniBus outbox requires exactly one hosted dispatcher or a named ExternalOutboxOwner."
                : "MiniBus dispatch ownership requires an active persistence factory with inbox and outbox enabled.");
        }

        if (factory is IMiniBusSchemaValidator validator)
        {
            await validator.ValidateSchemaAsync(outbox, processor.EnableSagas, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
