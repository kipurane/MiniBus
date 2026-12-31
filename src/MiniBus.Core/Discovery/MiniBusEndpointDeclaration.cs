namespace MiniBus.Core.Discovery;

/// <summary>Public topology labels only. Never include connection settings or message data.</summary>
public sealed record MiniBusEndpointDeclaration(
    string Environment, string Endpoint, string Persistence, EndpointDispatcher? Dispatcher,
    EndpointInput[] Inputs, EndpointHandler[] Handlers, EndpointRoute[] Routes);

public sealed record EndpointDispatcher(string Kind, string? Name);

public sealed record EndpointInput(
    string Identity, string Destination, string? Subscription, bool Retry, bool? RequiresSession);

public sealed record EndpointHandler(string Identity, string Handler);

public sealed record EndpointRoute(string Identity, string Operation, string Destination, bool RequiresSession);
