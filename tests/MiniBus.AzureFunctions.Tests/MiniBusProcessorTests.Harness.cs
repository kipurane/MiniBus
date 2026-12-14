using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.Testing;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Sagas;

namespace MiniBus.AzureFunctions.Tests;

public sealed partial class MiniBusProcessorTests
{
    [Fact]
    public async Task Harness_RedeliveryAfterCompletionFailureSkipsCommittedHandler()
    {
        await using var harness = new MiniBusProcessorHarness(
            services => services.AddScoped<IHandleMessages<HarnessStart>, HarnessHandler>(),
            routes => routes.MapCommand<HarnessChild>("children"),
            enableInbox: true);
        var message = harness.CreateMessage(new HarnessStart("order"), "one");
        harness.Fault = operation => operation == ProcessorOperation.Complete ? new TimeoutException() : null;

        await Assert.ThrowsAsync<TimeoutException>(() => harness.DeliverAsync(message));
        Assert.Empty(harness.Settlements);
        Assert.Single(harness.Dispatches);
        harness.Fault = null;
        await harness.DeliverAsync(message);

        Assert.Equal("children", Assert.Single(harness.Dispatches).Destination);
        Assert.Equal(new RecordedSettlement("one", ProcessorOperation.Complete, null, null),
            Assert.Single(harness.Settlements));
    }

    [Fact]
    public async Task Harness_SendFailureSchedulesRetryUsingScenarioTime()
    {
        await using var harness = new MiniBusProcessorHarness(
            services => services.AddScoped<IHandleMessages<HarnessStart>, HarnessHandler>(),
            routes =>
            {
                routes.MapCommand<HarnessChild>("children");
                routes.MapDelayedRetry<HarnessStart>("retry");
            },
            options => options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(3)));
        harness.Advance(TimeSpan.FromHours(2));
        harness.Fault = operation => operation == ProcessorOperation.Send ? new TimeoutException() : null;
        await harness.DeliverAsync(harness.CreateMessage(new HarnessStart("order"), "one"));

        var retry = Assert.Single(harness.Dispatches);
        Assert.Equal("retry", retry.Destination);
        Assert.Equal(harness.UtcNow.AddMinutes(3), retry.DueTime);
        Assert.Equal(ProcessorOperation.Complete, Assert.Single(harness.Settlements).Operation);
        harness.Advance(TimeSpan.FromMinutes(3));
        harness.Fault = null;
        await harness.DeliverAsync(retry.Message);
        Assert.Equal("children", harness.Dispatches.Last().Destination);
        Assert.Equal(2, harness.Settlements.Count);
    }

    [Fact]
    public async Task Harness_OrderedSagaTimeoutUsesControlledClockAndCompletes()
    {
        await using var harness = new MiniBusProcessorHarness(
            configureRoutes: routes => routes.MapScheduledMessage<HarnessTimeout>("timeouts"),
            configureSagas: registry => registry.Register<HarnessSaga, HarnessData>(),
            start: DateTimeOffset.UnixEpoch.AddDays(1));
        await harness.DeliverAsync(harness.CreateMessage(new HarnessStart("order"), "start"));
        var timeout = Assert.Single(harness.Dispatches);
        Assert.Equal(harness.UtcNow.AddMinutes(5), timeout.DueTime);
        var persistence = harness.Services.GetRequiredService<ISagaPersistence>();
        Assert.False((await persistence.LoadAsync<HarnessData>("order"))!.Data.IsCompleted);
        harness.Advance(TimeSpan.FromMinutes(5));
        await harness.DeliverAsync(timeout.Message);
        Assert.True((await persistence.LoadAsync<HarnessData>("order"))!.Data.IsCompleted);
        Assert.Equal(2, harness.Settlements.Count);
    }

    [Fact]
    public async Task Harness_CancellationAndDeadLetterHaveDistinctOutcomes()
    {
        await using var harness = new MiniBusProcessorHarness(
            services => services.AddScoped<IHandleMessages<HarnessStart>, HarnessHandler>(),
            routes => routes.MapCommand<HarnessChild>("children"));
        var message = harness.CreateMessage(new HarnessStart("order"), "one");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            harness.DeliverAsync(message, new CancellationToken(true)));
        Assert.Empty(harness.Settlements);
        harness.Fault = op => op == ProcessorOperation.Send ? new InvalidOperationException() : null;
        await harness.DeliverAsync(message);
        Assert.Empty(harness.Dispatches);
        var settlement = Assert.Single(harness.Settlements);
        Assert.Equal(ProcessorOperation.DeadLetter, settlement.Operation);
        Assert.NotEmpty(settlement.Reason!);
    }

    private sealed record HarnessStart(string Key) : ICommand;
    private sealed record HarnessChild(string Key) : ICommand;
    private sealed record HarnessTimeout(string Key) : ISagaTimeout;

    private sealed class HarnessHandler : IHandleMessages<HarnessStart>
    {
        public Task Handle(HarnessStart message, MiniBusContext context, CancellationToken cancellationToken) =>
            context.Send(new HarnessChild(message.Key), cancellationToken);
    }

    private sealed class HarnessData : ISagaData
    {
        public Guid Id { get; set; }
        public string CorrelationId { get; set; } = string.Empty;
        public bool IsCompleted { get; set; }
    }

    private sealed class HarnessSaga : MiniBusSaga<HarnessData>,
        IHandleSagaMessages<HarnessStart>, IHandleSagaMessages<HarnessTimeout>
    {
        public override void ConfigureHowToFindSaga(SagaMapper<HarnessData> mapper) =>
            mapper.StartsWith<HarnessStart>(m => m.Key).Correlate<HarnessTimeout>(m => m.Key);

        public Task Handle(HarnessStart message, MiniBusContext context, CancellationToken cancellationToken) =>
            RequestTimeout(new HarnessTimeout(message.Key), TimeSpan.FromMinutes(5), context, cancellationToken);

        public Task Handle(HarnessTimeout message, MiniBusContext context, CancellationToken cancellationToken)
        {
            MarkAsComplete();
            return Task.CompletedTask;
        }
    }
}
