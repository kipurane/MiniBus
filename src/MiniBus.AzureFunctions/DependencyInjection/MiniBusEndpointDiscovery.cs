using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.Core.Discovery;
using MiniBus.Core.Handlers;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;

namespace MiniBus.AzureFunctions.DependencyInjection;

public static class MiniBusEndpointDiscovery
{
    /// <summary>Inspect completed registrations without building the host or invoking factories.</summary>
    public static MiniBusEndpointDeclaration DescribeMiniBusEndpoint(this IServiceCollection services, string environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(environment);
        var registrations = services.Where(service => !service.IsKeyedService).ToArray();
        T? Instance<T>() where T : class
        {
            var descriptor = registrations.LastOrDefault(service => service.ServiceType == typeof(T));
            if (descriptor is null) return null;
            return descriptor.ImplementationInstance as T
                ?? throw new InvalidOperationException($"Discovery requires an instance registration for {typeof(T).Name}.");
        }

        var processor = Instance<MiniBusProcessorOptions>()
            ?? throw new InvalidOperationException("Register MiniBus Azure Functions before discovery.");
        var endpoint = Instance<MiniBusEndpointValidationOptions>()
            ?? throw new InvalidOperationException("Declare MiniBus endpoint inputs before discovery.");
        var routes = Instance<AzureServiceBusTransportRoutes>();
        var sagas = processor.EnableSagas ? Instance<SagaRegistry>() : null;
        string Identity(Type contract)
        {
            var identity = processor.MessageIdentities.GetIdentity(contract);
            if (identity == contract.AssemblyQualifiedName)
                throw new InvalidOperationException("Catalog messages require stable identity mappings.");
            return identity;
        }

        var inputs = endpoint.Inputs.Select(input =>
        {
            var identity = Identity(input.Contract);
            if (input.Identity is not null && input.Identity != identity)
                throw new InvalidOperationException("Declared input identity disagrees with the registry.");
            return new EndpointInput(identity, input.Destination, input.Subscription, input.Retry, input.RequiresSession);
        }).ToArray();

        var handlers = new List<EndpointHandler>();
        foreach (var registration in registrations)
        {
            var service = registration.ServiceType;
            if (service == typeof(IHandleMessages<>))
                throw new InvalidOperationException("Discovery requires closed handler registrations.");
            if (!service.IsConstructedGenericType || service.GetGenericTypeDefinition() != typeof(IHandleMessages<>))
                continue;
            var implementation = registration.ImplementationType ?? registration.ImplementationInstance?.GetType();
            handlers.Add(new(Identity(service.GenericTypeArguments[0]), implementation?.FullName ?? "factory"));
        }

        foreach (var saga in sagas?.Definitions ?? [])
        {
            foreach (var contract in saga.Rules.Keys)
                handlers.Add(new(Identity(contract), saga.SagaType.FullName!));
        }

        var mode = registrations.Any(service => service.ServiceType == typeof(IMiniBusPersistenceSessionFactory))
            ? processor.GetPersistenceMode() : PersistenceMode.Disabled;
        var hosted = registrations.Count(service => service.ServiceType == typeof(IHostedService)
            && (typeof(IMiniBusHostedOutboxDispatcher).IsAssignableFrom(service.ImplementationType)
                || service.ImplementationInstance is IMiniBusHostedOutboxDispatcher));
        var external = !string.IsNullOrWhiteSpace(endpoint.ExternalOutboxOwner);
        if (hosted + (external ? 1 : 0) != (mode == PersistenceMode.InboxAndOutbox ? 1 : 0))
            throw new InvalidOperationException("Discovery requires exactly one identifiable dispatcher for durable outbox endpoints only.");

        return new(environment, processor.EndpointName, mode.ToString(),
            hosted == 1 ? new("hosted", null) : external ? new("external", endpoint.ExternalOutboxOwner) : null,
            inputs, handlers.ToArray(), routes?.DescribeRoutes().Select(route =>
                new EndpointRoute(Identity(route.Contract), route.Operation, route.Destination, route.RequiresSession)).ToArray() ?? []);
    }
}
