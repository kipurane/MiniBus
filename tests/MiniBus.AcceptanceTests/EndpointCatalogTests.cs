using MiniBus.AzureServiceBus.Routing;
using MiniBus.Core.Contracts;
using MiniBus.Core.Discovery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.Tooling.Core;
using Billing = MiniBus.Samples.Billing.FunctionApp.Program;
using Inventory = MiniBus.Samples.Inventory.FunctionApp.Program;

namespace MiniBus.AcceptanceTests;

public sealed class EndpointCatalogTests
{
    private sealed record PlaceOrder : ICommand;

    [Fact]
    public void Discovery_RequiresStableIdentityAndUsesEffectiveScheduleDestination()
    {
        var services = new ServiceCollection();
        var identities = new MiniBus.Core.Identity.MiniBusMessageIdentityRegistry();
        services.AddMiniBusAzureFunctions(options => identities = options.MessageIdentities);
        services.AddMiniBusEndpointValidation(endpoint => endpoint.Queue<PlaceOrder>("orders"));
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<PlaceOrder>("orders");
        routes.MapScheduledMessage<PlaceOrder>("shadowed");
        routes.RequireSession("orders");
        services.AddSingleton(routes);
        Assert.Throws<InvalidOperationException>(() => services.DescribeMiniBusEndpoint("test"));

        identities.Map<PlaceOrder>("orders.place", "legacy");
        var declaration = services.DescribeMiniBusEndpoint("test");
        Assert.Equal("orders.place", Assert.Single(declaration.Inputs).Identity);
        Assert.Contains(new EndpointRoute("orders.place", "schedule", "orders", true), declaration.Routes);

        services.AddTransient(typeof(MiniBus.Core.Handlers.IHandleMessages<>), typeof(GenericHandler<>));
        Assert.Throws<InvalidOperationException>(() => services.DescribeMiniBusEndpoint("test"));
    }

    private sealed class GenericHandler<T> : MiniBus.Core.Handlers.IHandleMessages<T> where T : IMessage
    {
        public Task Handle(T message, MiniBus.Core.Context.MiniBusContext context, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    [Fact]
    public void Export_DescribesWorkersWithoutStartingServices()
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection().Build();
        settings["ServiceBus"] = "private-broker";
        settings["BillingSqlEnabled"] = "true";
        settings["BillingSql"] = "Server=private-sql;Database=private";
        var billing = Billing.ConfigureServices(new ServiceCollection(), settings).DescribeMiniBusEndpoint("dev");
        var inventory = Inventory.ConfigureServices(new ServiceCollection(), settings).DescribeMiniBusEndpoint("dev");
        var json = MiniBusEndpointCatalog.Export([billing, inventory]);
        Assert.DoesNotContain("private", json);
        var endpoints = MiniBusEndpointCatalog.Load(json);
        Assert.Equal(2, endpoints.Length);
        var worker = Assert.Single(endpoints.Single(x => x.Endpoint == "Billing").Variants);
        Assert.Equal("InboxAndOutbox", worker.Persistence);
        Assert.Equal(new EndpointDispatcher("external", "Billing timer or manual drain"), worker.Dispatcher);
        Assert.Contains(worker.Inputs, x => x.Subscription == "billing" && x.Identity == "billing.invoice-created");
        Assert.Contains(worker.Inputs, x => x.Retry && x.Destination == "billing-queue");
        Assert.Contains(worker.Handlers, x => x.Handler.EndsWith(".CreateInvoiceHandler") && x.Identity == "billing.create-invoice");
        Assert.Contains(worker.Handlers, x => x.Handler.EndsWith(".BillingSaga") && x.Identity == "billing.invoice-created");
        Assert.Contains(new EndpointRoute("inventory.reserve", "send", "inventory-queue", false), worker.Routes);
        Assert.Contains(new EndpointRoute("billing.invoice-created", "publish", "domain-events", false), worker.Routes);
        Assert.Contains(new EndpointRoute("billing.invoice-payment-timeout", "schedule", "billing-timeouts", false), worker.Routes);
        Assert.Contains(new EndpointRoute("billing.invoice-created", "retry", "billing-queue", false), worker.Routes);
        var direct = Assert.Single(endpoints.Single(x => x.Endpoint == "Inventory").Variants);
        Assert.Equal("Disabled", direct.Persistence);
        Assert.Null(direct.Dispatcher);
        Assert.Empty(direct.Routes);
        Assert.Equal("inventory.reserve", Assert.Single(direct.Inputs).Identity);
    }
}
