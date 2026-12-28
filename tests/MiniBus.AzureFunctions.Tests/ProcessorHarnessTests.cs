using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.Testing;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Sagas;

namespace MiniBus.AzureFunctions.Tests;

// Other processor tests listen to process-wide metrics and activities.
[CollectionDefinition(nameof(ProcessorHarnessTests), DisableParallelization = true)]
[Collection(nameof(ProcessorHarnessTests))]
public sealed class ProcessorHarnessTests
{
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Duplicate_UsesCommittedInboxOnlyWhenEnabled(bool inbox, int count)
    {
        await using var harness = CreateHarness(inbox);
        var message = harness.CreateMessage(new Start("A"));
        await harness.DeliverAsync(message);
        await harness.DeliverAsync(message);

        Assert.Equal(count, harness.Broker.Dispatches.Count);
        Assert.All(harness.Broker.Dispatches, attempt =>
        {
            Assert.Equal("events", attempt.Destination);
            Assert.Null(attempt.Failure);
            Assert.Equal("A", harness.ReadBody<Finished>(attempt.Message).Key);
        });
        Assert.Equal(2, harness.Broker.Settlements.Count);
        Assert.All(harness.Broker.Settlements, attempt =>
        {
            Assert.Equal(message.MessageId, attempt.Message.MessageId);
            Assert.Null(attempt.DeadLetterReason);
            Assert.Null(attempt.Failure);
        });
    }

    [Fact]
    public async Task RawEnvelopeWithoutId_RedeliveryUsesOneIdentityPerEnvelope()
    {
        await using var harness = CreateHarness(true);
        var template = harness.CreateMessage(new Start("A"));
        ServiceBusMessage CreateEnvelope() => new(template.Body) { Subject = template.Subject };
        var first = CreateEnvelope();
        await harness.DeliverAsync(first);
        await harness.DeliverAsync(first);
        Assert.Single(harness.Broker.Dispatches);
        await harness.DeliverAsync(CreateEnvelope());
        Assert.Equal(2, harness.Broker.Dispatches.Count);
        var ids = harness.Broker.Settlements.Select(s => s.Message.MessageId).ToArray();
        Assert.True(string.IsNullOrEmpty(first.MessageId));
        Assert.False(string.IsNullOrEmpty(ids[0]));
        Assert.Equal(ids[0], ids[1]);
        Assert.NotEqual(ids[0], ids[2]);
    }

    [Fact]
    public async Task FailedDispatch_SchedulesReplayAndCommitsOriginalIdentityOnlyOnSuccess()
    {
        await using var harness = CreateHarness(true, retry: true);
        harness.Advance(TimeSpan.FromHours(2));
        var failure = new TimeoutException("send failed");
        harness.Broker.FailNext(BrokerOperation.Send, failure);
        var message = harness.CreateMessage(new Start("A"));
        await harness.DeliverAsync(message);
        Assert.Same(failure, harness.Broker.Dispatches[0].Failure);
        var retry = harness.Broker.Dispatches[1];
        Assert.Equal("retry", retry.Destination);
        Assert.Null(retry.Failure);
        Assert.Equal(harness.UtcNow.AddMinutes(1), retry.DueTime);
        Assert.NotEqual(message.MessageId, retry.Message.MessageId);
        harness.Advance(TimeSpan.FromMinutes(1));
        await harness.DeliverAsync(retry.Message);
        Assert.Equal(3, harness.Broker.Dispatches.Count);
        Assert.Equal(retry.Message.MessageId, harness.Broker.Settlements[1].Message.MessageId);
        await harness.DeliverAsync(message);
        Assert.Equal(3, harness.Broker.Dispatches.Count);
        Assert.Null(harness.Broker.Dispatches[2].Failure);
        Assert.Equal("events", harness.Broker.Dispatches[2].Destination);
        Assert.Equal(3, harness.Broker.Settlements.Count);
        Assert.All(harness.Broker.Settlements, s => Assert.Null(s.DeadLetterReason));
    }

    [Fact]
    public async Task InvalidSession_DeadLettersWithoutHandlerOrRetryAndSkipsCommittedDuplicates()
    {
        var handler = new Handler();
        await using var harness = new ProcessorHarness(scenario =>
        {
            scenario.EnableInbox = true;
            scenario.Services.AddSingleton<IHandleMessages<Start>>(handler);
            scenario.Routes.MapEvent<Finished>("events");
            scenario.Routes.MapDelayedRetry<Start>("retry");
            scenario.ConfigureProcessor = options =>
            {
                options.Recoverability.ImmediateRetries = 1;
                options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1));
            };
        });
        var message = harness.CreateMessage(new Start("A"));
        message.SessionId = " ";
        await harness.DeliverAsync(message);
        Assert.Equal(RecoverabilityDecisionMaker.PermanentFailureDeadLetterReason,
            Assert.Single(harness.Broker.Settlements).DeadLetterReason);
        Assert.Empty(harness.Broker.Dispatches);

        Assert.Equal(0, handler.Calls);
        message.SessionId = "valid";
        await harness.DeliverAsync(message);
        Assert.Null(harness.Broker.Settlements[1].DeadLetterReason);
        Assert.Single(harness.Broker.Dispatches);

        message.SessionId = " ";
        await harness.DeliverAsync(message);
        Assert.Null(harness.Broker.Settlements[2].DeadLetterReason);
        Assert.Equal(1, handler.Calls);
        Assert.Single(harness.Broker.Dispatches);
    }

    [Fact]
    public Task SessionLockLost_PropagatesAfterCommitAndRedeliveryOnlySettles() =>
        VerifyFailedCompletionAsync(new ServiceBusException("lost", ServiceBusFailureReason.SessionLockLost), "order-A");

    [Fact]
    public Task FailedCompletion_PropagatesWithoutRetryAndRedeliveryOnlySettles() =>
        VerifyFailedCompletionAsync(new TimeoutException("lock lost"), null);

    private static async Task VerifyFailedCompletionAsync<TException>(TException failure, string? sessionId)
        where TException : Exception
    {
        await using var harness = CreateHarness(true, retry: true);
        harness.Broker.FailNext(BrokerOperation.Complete, failure);
        var message = harness.CreateMessage(new Start("A"));
        message.SessionId = sessionId;

        Assert.Same(failure, await Assert.ThrowsAsync<TException>(() => harness.DeliverAsync(message)));
        Assert.Same(failure, Assert.Single(harness.Broker.Settlements).Failure);
        Assert.Equal(sessionId, Assert.Single(harness.Broker.Dispatches).Message.SessionId);

        await harness.DeliverAsync(message);
        Assert.Single(harness.Broker.Dispatches);
        Assert.Equal(2, harness.Broker.Settlements.Count);
        Assert.Null(harness.Broker.Settlements[1].Failure);
        Assert.Null(harness.Broker.Settlements[1].DeadLetterReason);
    }

    [Fact]
    public async Task FailedRetrySchedule_LeavesDeliveryUnsettledAndAvailableForReplay()
    {
        await using var harness = CreateHarness(true, retry: true);
        var message = harness.CreateMessage(new Start("A"));
        harness.Broker.FailNext(BrokerOperation.Send, new TimeoutException());
        var failure = new TimeoutException("schedule failed");
        harness.Broker.FailNext(BrokerOperation.Schedule, failure);
        Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() => harness.DeliverAsync(message)));
        Assert.Same(failure, harness.Broker.Dispatches[1].Failure);
        Assert.Empty(harness.Broker.Settlements);
        await harness.DeliverAsync(message);
        Assert.Null(Assert.Single(harness.Broker.Settlements).DeadLetterReason);
        Assert.Null(harness.Broker.Dispatches[2].Failure);
    }

    [Fact]
    public async Task CancelledDelivery_DoesNotDispatchOrSettle()
    {
        await using var harness = CreateHarness(false);
        var message = harness.CreateMessage(new Start("A"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => harness.DeliverAsync(message, new CancellationToken(true)));
        Assert.Empty(harness.Broker.Dispatches);
        Assert.Empty(harness.Broker.Settlements);
    }

    [Fact]
    public async Task ExhaustedFailure_RecordsDeadLetterDetails()
    {
        await using var harness = CreateHarness(true, retry: true);
        harness.Broker.FailNext(BrokerOperation.Send, new TimeoutException("first failure"));
        harness.Broker.FailNext(BrokerOperation.Send, new TimeoutException("retry failed"));
        await harness.DeliverAsync(harness.CreateMessage(new Start("A")));
        Assert.Null(Assert.Single(harness.Broker.Settlements).DeadLetterReason);
        var retry = harness.Broker.Dispatches[1];
        harness.Advance(TimeSpan.FromMinutes(1));
        await harness.DeliverAsync(retry.Message);

        Assert.Equal(3, harness.Broker.Dispatches.Count);
        Assert.Equal(2, harness.Broker.Settlements.Count);
        var settlement = harness.Broker.Settlements[1];
        Assert.Equal(retry.Message.MessageId, settlement.Message.MessageId);
        Assert.Null(settlement.Failure);
        Assert.Equal(RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason, settlement.DeadLetterReason);
        Assert.Contains("retry failed", settlement.Description);
    }

    [Fact]
    public async Task ImmediateRetryBudget_ResetsWhenScenarioClockReachesWindow()
    {
        var window = TimeSpan.FromDays(1);
        await using var harness = new ProcessorHarness(scenario =>
        {
            scenario.Services.AddScoped<IHandleMessages<Start>, Handler>();
            scenario.Routes.MapEvent<Finished>("events");
            scenario.ConfigureProcessor = options =>
            {
                options.Recoverability.ImmediateRetries = 1;
                options.Recoverability.ImmediateRetryBudget = new ImmediateRetryBudget(1, window, options.Clock);
            };
        });

        async Task FailFirstSend()
        {
            harness.Broker.FailNext(BrokerOperation.Send, new TimeoutException());
            await harness.DeliverAsync(harness.CreateMessage(new Start("A")));
        }

        await FailFirstSend();
        harness.Advance(window - TimeSpan.FromTicks(1));
        await FailFirstSend();
        harness.Advance(TimeSpan.FromTicks(1));
        await FailFirstSend();

        Assert.Equal(5, harness.Broker.Dispatches.Count);
        Assert.Collection(harness.Broker.Settlements,
            first => Assert.Null(first.DeadLetterReason),
            second => Assert.Equal(RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason, second.DeadLetterReason),
            third => Assert.Null(third.DeadLetterReason));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrderedSaga_UsesManualDeadlineAndIgnoresLateTimeout(bool inbox)
    {
        await using var harness = new ProcessorHarness(scenario =>
        {
            scenario.EnableInbox = inbox;
            scenario.Sagas.Register<Workflow, State>();
            scenario.Routes.MapScheduledMessage<Timeout>("timeouts");
            scenario.Routes.MapCommand<Finish>("finish");
        });
        Assert.Throws<ArgumentOutOfRangeException>(() => harness.Advance(TimeSpan.FromTicks(-1)));
        await harness.DeliverAsync(harness.CreateMessage(new Start("A")));
        var timeout = Assert.Single(harness.Broker.Dispatches);
        Assert.Equal(harness.UtcNow.AddMinutes(5), timeout.DueTime);
        harness.Advance(TimeSpan.FromMinutes(5));
        await harness.DeliverAsync(timeout.Message);
        await harness.DeliverAsync(harness.CreateMessage(new Timeout("A")));
        Assert.Equal(2, harness.Broker.Dispatches.Count);
        var finish = harness.Broker.Dispatches[1];
        Assert.Equal("finish", finish.Destination);
        Assert.Equal("started-A", harness.ReadBody<Finish>(finish.Message).Value);
        Assert.Equal(3, harness.Broker.Settlements.Count);
        Assert.All(harness.Broker.Settlements, s => Assert.Null(s.DeadLetterReason));
    }

    [Fact]
    public async Task EarlyEvent_RetriesAfterStarterAndCommitsOnlyOnSuccess()
    {
        await using var harness = CreateSagaHarness();
        var original = harness.CreateMessage(new Finished("A"));
        await harness.DeliverAsync(original);
        var retry = Assert.Single(harness.Broker.Dispatches);
        Assert.Equal("retry", retry.Destination);
        Assert.Equal(harness.UtcNow.AddMinutes(1), retry.DueTime);
        Assert.Null(Assert.Single(harness.Broker.Settlements).DeadLetterReason);

        await harness.DeliverAsync(harness.CreateMessage(new Start("A")));
        Assert.Equal(2, harness.Broker.Dispatches.Count);
        var timeout = harness.Broker.Dispatches[1];
        Assert.Equal("timeouts", timeout.Destination);

        harness.Advance(TimeSpan.FromMinutes(1));
        await harness.DeliverAsync(retry.Message);
        Assert.Equal(3, harness.Broker.Dispatches.Count);
        Assert.Equal("started-A", harness.ReadBody<Finish>(harness.Broker.Dispatches[2].Message).Value);
        await harness.DeliverAsync(original);
        Assert.Equal(3, harness.Broker.Dispatches.Count);

        harness.Advance(TimeSpan.FromMinutes(4));
        await harness.DeliverAsync(timeout.Message);
        Assert.Equal(4, harness.Broker.Dispatches.Count);
        await harness.DeliverAsync(harness.CreateMessage(new Finished("A")));
        await harness.DeliverAsync(harness.CreateMessage(new Timeout("A")));
        await harness.DeliverAsync(harness.CreateMessage(new Timeout("missing")));
        Assert.Equal(4, harness.Broker.Dispatches.Count);
        Assert.Equal(8, harness.Broker.Settlements.Count);
        Assert.All(harness.Broker.Settlements, s => Assert.Null(s.DeadLetterReason));
    }

    [Fact]
    public async Task MissingStarter_DeadLettersAfterLastDelayWithoutExposingKey()
    {
        await using var harness = CreateSagaHarness();
        await harness.DeliverAsync(harness.CreateMessage(new Finished("private-key")));
        var retry = Assert.Single(harness.Broker.Dispatches);
        Assert.Null(Assert.Single(harness.Broker.Settlements).DeadLetterReason);

        harness.Advance(TimeSpan.FromMinutes(1));
        await harness.DeliverAsync(retry.Message);
        Assert.Single(harness.Broker.Dispatches);
        Assert.Equal(2, harness.Broker.Settlements.Count);
        var exhausted = harness.Broker.Settlements[1];
        Assert.Equal(RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason, exhausted.DeadLetterReason);
        Assert.Contains(nameof(MissingSagaException), exhausted.Description);
        Assert.DoesNotContain("private-key", exhausted.Description);
    }

    private static ProcessorHarness CreateSagaHarness() => new(scenario =>
    {
        scenario.EnableInbox = true;
        scenario.Sagas.Register<Workflow, State>();
        scenario.Routes.MapScheduledMessage<Timeout>("timeouts");
        scenario.Routes.MapCommand<Finish>("finish");
        scenario.Routes.MapDelayedRetry<Finished>("retry");
        scenario.ConfigureProcessor = options => options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1));
    });

    private static ProcessorHarness CreateHarness(bool inbox, bool retry = false) => new(scenario =>
    {
        scenario.EnableInbox = inbox;
        scenario.Services.AddScoped<IHandleMessages<Start>, Handler>();
        scenario.Routes.MapEvent<Finished>("events");
        if (retry)
        {
            scenario.Routes.MapDelayedRetry<Start>("retry");
            scenario.ConfigureProcessor = options => options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1));
        }
    });

    public record Start(string Key) : ICommand;
    public record Finished(string Key) : IEvent;
    public record Finish(string Value) : ICommand;
    public record Timeout(string Key) : ISagaTimeout;

    private sealed class Handler : IHandleMessages<Start>
    {
        public int Calls { get; private set; }

        public Task Handle(Start message, MiniBusContext context, CancellationToken token)
        {
            Calls++;
            return context.Publish(new Finished(message.Key), token);
        }
    }

    public sealed class State : ISagaData
    {
        public Guid Id { get; set; }
        public string CorrelationId { get; set; } = "";
        public bool IsCompleted { get; set; }
        public string Value { get; set; } = "";
    }

    public sealed class Workflow : MiniBusSaga<State>, IHandleSagaMessages<Start>,
        IHandleSagaMessages<Finished>, IHandleSagaMessages<Timeout>
    {
        public override void ConfigureHowToFindSaga(SagaMapper<State> mapper)
            => mapper.StartsWith<Start>(m => m.Key)
                .Correlate<Finished>(m => m.Key, MissingSagaPolicy.Retry)
                .Correlate<Timeout>(m => m.Key, MissingSagaPolicy.Retry);

        public Task Handle(Finished message, MiniBusContext context, CancellationToken token)
            => context.Send(new Finish(Data.Value), token);

        public Task Handle(Start message, MiniBusContext context, CancellationToken token)
        {
            Data.Value = "started-" + message.Key;
            return RequestTimeout(new Timeout(message.Key), TimeSpan.FromMinutes(5), context, token);
        }

        public Task Handle(Timeout message, MiniBusContext context, CancellationToken token)
        {
            MarkAsComplete();
            return context.Send(new Finish(Data.Value), token);
        }
    }
}
