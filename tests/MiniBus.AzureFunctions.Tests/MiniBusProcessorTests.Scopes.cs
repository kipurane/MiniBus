using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureFunctions.Processing.Pipeline;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.Core.Auditing;
using MiniBus.Core.Context;
using MiniBus.Core.Handlers;
using MiniBus.Core.Headers;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;

namespace MiniBus.AzureFunctions.Tests;

public sealed partial class MiniBusProcessorTests
{
    [Fact]
    public async Task AttemptScope_OverlappingDeliveriesDisposeIndependently()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = new List<ScopeProbe>();
        await using var provider = BuildScopedProvider((probe, _) =>
        {
            attempts.Add(probe);
            return attempts.Count == 1 ? release.Task : Task.CompletedTask;
        });
        var processor = provider.GetRequiredService<MiniBusProcessor>();

        var first = processor.ProcessAsync(ScopedMessage());
        try
        {
            await processor.ProcessAsync(ScopedMessage());
            Assert.Equal(2, attempts.Count);
            Assert.NotSame(attempts[0], attempts[1]);
            Assert.Equal(0, attempts[0].Disposals);
            Assert.Equal(1, attempts[1].Disposals);
        }
        finally
        {
            release.SetResult();
            await first;
        }

        Assert.Equal(1, attempts[0].Disposals);
    }

    [Fact]
    public async Task AttemptScope_ImmediateRetryDisposesBeforeSharingFreshStateWithSagaAndAudit()
    {
        var attempts = new List<ScopeProbe>();
        ScopeProbe? saga = null;
        ScopeProbe? audit = null;
        var registry = new SagaRegistry();
        registry.Register<CompletingSaga, BillingSagaData>();
        await using var provider = BuildScopedProvider((probe, _) =>
        {
            attempts.Add(probe);
            if (attempts.Count == 1)
            {
                return Task.FromException(new InvalidOperationException("retry"));
            }

            Assert.Equal(1, attempts[0].Disposals);
            return Task.CompletedTask;
        }, services =>
        {
            services.AddSingleton(registry);
            services.AddSingleton<ISagaPersistence, InMemorySagaPersistence>();
            services.AddSingleton<SagaInvoker>();
            services.AddScoped(sp =>
            {
                saga = sp.GetRequiredService<ScopeProbe>();
                return new CompletingSaga();
            });
            services.AddScoped<IMiniBusAuditWriter>(sp =>
            {
                audit = sp.GetRequiredService<ScopeProbe>();
                return new RecordingAuditWriter();
            });
        }, enableSagas: true);
        var actions = new RecordingMessageActions();

        await provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(ScopedMessage(), actions);

        Assert.NotNull(actions.CompletedMessage);
        Assert.Equal(2, attempts.Count);
        Assert.NotSame(attempts[0], attempts[1]);
        Assert.Same(attempts[1], saga);
        Assert.Same(saga, audit);
        Assert.All(attempts, probe => Assert.Equal(1, probe.Disposals));
    }

    [Fact]
    public async Task AttemptScope_CancellationDisposesWithoutSettlementOrRetry()
    {
        using var cancellation = new CancellationTokenSource();
        var attempts = new List<ScopeProbe>();
        await using var provider = BuildScopedProvider((probe, token) =>
        {
            attempts.Add(probe);
            cancellation.Cancel();
            return Task.FromCanceled(token);
        });
        var actions = new RecordingMessageActions();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(ScopedMessage(), actions, cancellation.Token));

        Assert.Equal(1, Assert.Single(attempts).Disposals);
        Assert.Equal(0, actions.SettlementAttempts);
    }

    [Fact]
    public async Task AttemptScope_PropagatedFailureAwaitsDisposal()
    {
        ScopeProbe? attempt = null;
        var failure = new InvalidOperationException("handler");
        await using var provider = BuildScopedProvider((probe, _) =>
        {
            attempt = probe;
            return Task.FromException(failure);
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(ScopedMessage()));

        Assert.Same(failure, error);
        Assert.Equal(1, attempt?.Disposals);
    }

    [Theory]
    [InlineData("handler")]
    [InlineData("cancellation")]
    [InlineData("settlement")]
    public async Task AttemptScope_DisposalFailurePreservesPrimaryError(string source)
    {
        using var cancellation = new CancellationTokenSource();
        var logs = new RecordingLoggerFactory();
        Exception primary = source == "cancellation"
            ? new OperationCanceledException(cancellation.Token)
            : new InvalidOperationException(source);
        var cleanup = new InvalidOperationException("cleanup");
        await using var provider = BuildScopedProvider((probe, _) =>
        {
            probe.Failure = cleanup;
            if (source == "cancellation")
            {
                cancellation.Cancel();
            }

            return source == "settlement" ? Task.CompletedTask : Task.FromException(primary);
        }, services => services.AddSingleton<ILoggerFactory>(logs));
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var actions = new RecordingMessageActions { OnSettlement = () => Task.FromException(primary) };

        var error = await Record.ExceptionAsync(() => source == "handler"
            ? processor.ProcessAsync(ScopedMessage())
            : processor.ProcessAsync(ScopedMessage(), actions, cancellation.Token));

        Assert.Same(primary, error);
        Assert.Equal(source == "settlement" ? 1 : 0, actions.SettlementAttempts);
        Assert.Single(logs.Entries, entry => ReferenceEquals(entry.Exception, cleanup));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttemptScope_DisposalFailureRecordsOneFailedAttempt(bool retryPending)
    {
        using var metrics = new RecordingMeterListener(MiniBusProcessingMetrics.MeterName);
        var logs = new RecordingLoggerFactory();
        var failure = new InvalidOperationException("cleanup");
        var calls = 0;
        await using var provider = BuildScopedProvider((probe, _) =>
        {
            calls++;
            probe.Failure = failure;
            return retryPending ? Task.FromException(new InvalidOperationException("retry")) : Task.CompletedTask;
        }, services => services.AddSingleton<ILoggerFactory>(logs));
        var actions = new RecordingMessageActions();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(ScopedMessage(), actions));

        Assert.Same(failure, error);
        Assert.Equal(1, calls);
        Assert.Equal(retryPending ? 0 : 1, actions.SettlementAttempts);
        if (!retryPending)
        {
            Assert.NotNull(actions.CompletedMessage);
            AssertOperations(metrics, ("complete", "completed"));
        }

        AssertFailedAttempt(metrics);
        Assert.DoesNotContain(metrics.Measurements, m => m.InstrumentName == MiniBusProcessingMetrics.ProcessingRetriesInstrumentName);
        Assert.Single(logs.Entries, entry => entry.EventId == MiniBusProcessingLogEvents.ProcessingFailed);
        Assert.DoesNotContain(logs.Entries, entry => entry.EventId == MiniBusProcessingLogEvents.ProcessingCompleted
            || entry.EventId == MiniBusProcessingLogEvents.ProcessingRetried);
    }

    private static ServiceBusReceivedMessage ScopedMessage() => CreateMessage(new Dictionary<string, object>
    {
        [MiniBusHeaderNames.MessageType] = typeof(CompleteBillingSaga).AssemblyQualifiedName!
    });

    private static ServiceProvider BuildScopedProvider(
        Func<ScopeProbe, CancellationToken, Task> handle,
        Action<IServiceCollection>? configureServices = null,
        bool enableSagas = false)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMessageSerializer>(new RecordingSerializer(new CompleteBillingSaga("billing-1")));
        services.AddSingleton<IAzureServiceBusSender>(new RecordingSender());
        services.AddSingleton<AzureServiceBusTransportRoutes>();
        services.AddScoped<ScopeProbe>();
        services.AddTransient<IHandleMessages<CompleteBillingSaga>>(sp =>
            new ScopedHandler(sp.GetRequiredService<ScopeProbe>(), handle));
        configureServices?.Invoke(services);
        services.AddMiniBusAzureFunctions(options =>
        {
            options.EnableSagas = enableSagas;
            options.Recoverability.ImmediateRetries = 1;
        });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private sealed class ScopedHandler(ScopeProbe probe, Func<ScopeProbe, CancellationToken, Task> handle)
        : IHandleMessages<CompleteBillingSaga>
    {
        public Task Handle(CompleteBillingSaga message, MiniBusContext context, CancellationToken cancellationToken)
            => handle(probe, cancellationToken);
    }

    private sealed class ScopeProbe : IAsyncDisposable
    {
        public int Disposals { get; private set; }
        public Exception? Failure { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            Disposals++;
            if (Failure is not null)
            {
                throw Failure;
            }
        }
    }
}
