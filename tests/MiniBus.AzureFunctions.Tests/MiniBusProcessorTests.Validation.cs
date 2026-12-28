using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.Core.Handlers;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;

namespace MiniBus.AzureFunctions.Tests;

public sealed partial class MiniBusProcessorTests
{
    private sealed class SessionTriggers
    {
        [Function("Input")]
        public void Input([ServiceBusTrigger("input", IsSessionsEnabled = true)] string body) { }

        [Function("Retry")]
        public void Retry([ServiceBusTrigger("retry", IsSessionsEnabled = true)] string body) { }

        [Function("Event")]
        public void Event([ServiceBusTrigger("events", "sub", IsSessionsEnabled = true)] string body) { }
    }

    [Theory]
    [InlineData("input")]
    [InlineData("retry")]
    [InlineData("events")]
    [InlineData(null)]
    public async Task Startup_ChecksSessionModes(string? mismatch)
    {
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddMiniBusAzureFunctions();
            services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
            services.AddScoped<HandlerRecorder>();
            services.AddScoped<IHandleMessages<TestCommand>, RecordingCommandHandler>();
            var routes = new AzureServiceBusTransportRoutes();
            routes.MapCommand<TestCommand>("input");
            routes.MapDelayedRetry<TestCommand>("retry");
            routes.MapEvent<OutgoingEvent>("events");
            services.AddSingleton(routes);
            services.AddMiniBusEndpointValidation(endpoint =>
            {
                endpoint.IncludeTriggersFromAssemblyOf<SessionTriggers>();
                endpoint.Queue<TestCommand>("input", requiresSession: mismatch != "input");
                endpoint.RetryQueue<TestCommand>("retry", requiresSession: mismatch != "retry");
                endpoint.Subscription<OutgoingEvent>("events", "sub", requiresSession: mismatch != "events");
                endpoint.AllowUnhandledEvent<OutgoingEvent>();
            });
        }).Build();

        if (mismatch != null)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
            Assert.Contains("Session mode mismatch", error.Message);
            Assert.Contains(mismatch, error.Message);
            return;
        }

        await host.StartAsync();
        await host.StopAsync();
    }

    [Fact]
    public async Task Startup_AcceptsDedicatedCommandRetryTrigger()
    {
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddMiniBusAzureFunctions(options => options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1)));
            services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
            services.AddScoped<HandlerRecorder>();
            services.AddScoped<IHandleMessages<TestCommand>, RecordingCommandHandler>();
            services.AddSingleton<IAzureServiceBusSender, RecordingSender>();
            var routes = new AzureServiceBusTransportRoutes();
            routes.MapCommand<TestCommand>("input");
            routes.MapDelayedRetry<TestCommand>("retry");
            services.AddSingleton(routes);
            services.AddMiniBusEndpointValidation(endpoint =>
            {
                endpoint.Queue<TestCommand>("input");
                endpoint.RetryQueue<TestCommand>("retry");
            });
        }).Build();

        await host.StartAsync();
        await host.StopAsync();
    }

    [Theory]
    [InlineData("serializer", "IMessageSerializer")]
    [InlineData("handler", "TestCommand")]
    [InlineData("dependency", "HandlerRecorder")]
    [InlineData("identity", "identity")]
    [InlineData("route", "other")]
    [InlineData("trigger", "No Service Bus trigger")]
    [InlineData("missing-session", "No Service Bus trigger")]
    [InlineData("missing-ordinary", "No Service Bus trigger")]
    [InlineData("retry", "local queue")]
    [InlineData("saga", "SagaInvoker")]
    public async Task Startup_RejectsInvalidInputBeforeHostedServicesStart(string fault, string diagnostic)
    {
        var probe = new StartupProbe();
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton<IHostedService>(probe);
            services.AddMiniBusAzureFunctions(options =>
            {
                options.EnableSagas = fault == "saga";
                options.MessageIdentities.Map<TestCommand>("test");
                if (fault == "retry")
                {
                    options.Recoverability.DelayedRetries.Add(TimeSpan.FromSeconds(1));
                }
            });
            services.AddMiniBusEndpointValidation(endpoint =>
            {
                if (fault == "trigger")
                {
                    endpoint.IncludeTriggersFrom<StartupProbe>();
                }

                if (fault is "missing-session" or "missing-ordinary")
                {
                    endpoint.Queue<TestCommand>("input", requiresSession: fault == "missing-session");
                }
                else
                {
                    endpoint.Queue<TestCommand>("input", fault == "identity" ? "wrong" : "test");
                }
            });
            if (fault != "serializer")
            {
                services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
            }

            if (fault != "handler")
            {
                services.AddScoped<IHandleMessages<TestCommand>, RecordingCommandHandler>();
            }

            if (fault != "dependency")
            {
                services.AddScoped<HandlerRecorder>();
            }

            var routes = new AzureServiceBusTransportRoutes();
            routes.MapCommand<TestCommand>(fault == "route" ? "other" : "input");
            routes.MapDelayedRetry<TestCommand>("remote");
            services.AddSingleton(routes);
        }).Build();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains(diagnostic, error.Message);
        Assert.False(probe.Started);
    }

    [Theory]
    [InlineData(false, true, "ISagaPersistence")]
    [InlineData(true, false, "OutgoingEvent")]
    [InlineData(true, true, "saga dependency")]
    [InlineData(true, true, null)]
    public async Task Startup_RecognizesSagaOnlyCommandsAndExplicitlyIgnoredEvents(
        bool persistence, bool ignored, string? diagnostic)
    {
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddMiniBusAzureFunctions(options => options.EnableSagas = true);
            services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
            var registry = new SagaRegistry();
            registry.Register<BillingSaga, BillingSagaData>();
            services.AddSingleton(registry);
            services.AddSingleton<SagaInvoker>();
            if (diagnostic == "saga dependency")
            {
                services.AddScoped<BillingSaga>(_ => throw new InvalidOperationException("Missing saga dependency."));
            }

            if (persistence)
            {
                services.AddSingleton<ISagaPersistence, InMemorySagaPersistence>();
            }

            services.AddMiniBusEndpointValidation(endpoint =>
            {
                endpoint.Queue<StartBillingSaga>("input");
                endpoint.Subscription<OutgoingEvent>("events", "billing");
                if (ignored)
                {
                    endpoint.AllowUnhandledEvent<OutgoingEvent>();
                }
            });
        }).Build();

        if (diagnostic is null)
        {
            await host.StartAsync();
            await host.StopAsync();
            return;
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains(diagnostic, error.Message);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    public async Task Startup_DurableOutboxRequiresOneOwner(bool hosted, bool external, bool valid)
    {
        var factory = new ValidatingFactory();
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddMiniBusAzureFunctions();
            services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
            services.AddSingleton<IMiniBusPersistenceSessionFactory>(factory);
            if (hosted)
            {
                services.AddHostedService<StartupProbe>();
            }

            services.AddMiniBusEndpointValidation(endpoint =>
            {
                endpoint.Subscription<OutgoingEvent>("events", "billing");
                endpoint.AllowUnhandledEvent<OutgoingEvent>();
                endpoint.ExternalOutboxOwner = external ? "timer" : null;
            });
        }).Build();

        if (valid)
        {
            await host.StartAsync();
            await host.StopAsync();
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
            Assert.Contains("ExternalOutboxOwner", error.Message);
        }

        Assert.Equal(valid, factory.Checked);
    }

    private sealed class ValidatingFactory : IMiniBusPersistenceSessionFactory, IMiniBusSchemaValidator
    {
        public bool Checked { get; private set; }

        public Task ValidateSchemaAsync(bool outbox, bool sagas, CancellationToken cancellationToken = default)
        {
            Assert.True(outbox);
            Assert.False(sagas);
            Checked = true;
            return Task.CompletedTask;
        }

        public ValueTask<IMiniBusPersistenceSession> CreateAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class StartupProbe : IHostedService, IMiniBusHostedOutboxDispatcher
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
