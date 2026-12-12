using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureFunctions.Processing.Pipeline;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Auditing;
using MiniBus.Core.ClaimCheck;
using MiniBus.Core.Handlers;
using MiniBus.Core.Persistence;
using MiniBus.Core.Recoverability;

namespace MiniBus.AzureFunctions.Tests;

public sealed partial class MiniBusProcessorTests
{
    [Fact]
    public async Task ProcessAsync_RedactedPropagationKeepsOriginalExceptionAndOmitsTraceStatusText()
    {
        using var activities = new RecordingActivityListener();
        var logs = new RecordingLoggerFactory();
        var error = new TimeoutException("private");
        var processor = CreateProcessor(new ThrowingSerializer(), services =>
        {
            services.AddSingleton<ILoggerFactory>(logs);
            services.AddSingleton<IMiniBusClaimCheckPayloadStore>(new RecordingClaimCheckPayloadStore { Exception = error });
        }, options =>
        {
            options.Recoverability.RedactExceptionMessages = true;
            options.Recoverability.DeadLetterAfterRetriesExhausted = false;
        });
        var actions = new RecordingMessageActions();

        Assert.Same(error, await Assert.ThrowsAsync<TimeoutException>(() =>
            processor.ProcessAsync(CreateMessage(CreateClaimCheckProperties()), actions)));

        Assert.Equal(0, actions.SettlementAttempts);
        var activity = Assert.Single(activities.Activities);
        Assert.Null(activity.StatusDescription);
        Assert.Equal(typeof(TimeoutException).FullName, GetTag(activity, MiniBusProcessingTraceTags.ExceptionType));
        Assert.Null(GetTag(activity, MiniBusProcessingTraceTags.ExceptionMessage));
        Assert.Null(Assert.Single(logs.Entries, e => e.EventId == MiniBusProcessingLogEvents.ProcessingFailed).Exception);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessAsync_InboxOutageSchedulesOnlyRoutableMessages(bool known)
    {
        var sender = new RecordingSender();
        var audit = new RecordingAuditWriter();
        var processor = CreateProcessor(new ThrowingSerializer(), services =>
        {
            services.AddSingleton<IMiniBusAuditWriter>(audit);
            services.AddSingleton<IMiniBusPersistenceSessionFactory>(new OfflineInbox());
            RegisterTransport(services, sender, routes => routes.MapCommand<TestCommand>("billing"));
        }, options => options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1)));
        var properties = CreateClaimCheckProperties();
        if (!known)
        {
            properties[MiniBusHeaderNames.MessageType] = "unknown";
        }
        var message = CreateMessage(properties);
        var actions = new RecordingMessageActions();

        await processor.ProcessAsync(message, actions);

        var record = Assert.Single(audit.Records);
        Assert.Null(record.Body);
        Assert.Equal(1, actions.SettlementAttempts);
        if (known)
        {
            Assert.Same(message, actions.CompletedMessage);
            Assert.Single(sender.Schedules);
            Assert.Equal(MiniBusAuditProcessingOutcome.DelayedRetryScheduled, record.Outcome);
            Assert.NotNull(record.ClaimCheck);
        }
        else
        {
            Assert.Same(message, actions.DeadLetteredMessage);
            Assert.Equal(RecoverabilityDecisionMaker.PermanentFailureDeadLetterReason, actions.DeadLetterReason);
            Assert.Empty(sender.Schedules);
            Assert.Null(record.ClaimCheck);
        }
    }

    private sealed class OfflineInbox : IMiniBusPersistenceSessionFactory
    {
        public ValueTask<IMiniBusPersistenceSession> CreateAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromException<IMiniBusPersistenceSession>(new TimeoutException("offline"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessAsync_CommittedDuplicateSkipsRetiredIdentityEvenWithAuditing(bool malformed)
    {
        var audit = new RecordingAuditWriter();
        var session = new RecordingPersistenceSession { IsProcessed = true };
        var processor = CreateProcessor(new ThrowingSerializer(), services =>
        {
            services.AddSingleton<IMiniBusAuditWriter>(audit);
            services.AddSingleton<IMiniBusPersistenceSessionFactory>(new RecordingPersistenceSessionFactory(session));
        });
        var properties = CreateClaimCheckProperties();
        properties[MiniBusHeaderNames.MessageType] = "retired.contract";
        if (malformed)
        {
            properties.Remove(MiniBusClaimCheckHeaderNames.BlobName);
            properties[MiniBusRecoverabilityHeaderNames.DelayedAttempt] = "-1";
        }
        var message = CreateMessage(properties);
        var actions = new RecordingMessageActions();

        await processor.ProcessAsync(message, actions);

        Assert.Same(message, actions.CompletedMessage);
        var record = Assert.Single(audit.Records);
        Assert.Equal(MiniBusAuditProcessingOutcome.SkippedDuplicate, record.Outcome);
        Assert.Null(record.Body);
        Assert.Equal(!malformed, record.ClaimCheck is not null);
    }

    [Theory]
    [InlineData(MiniBusHeaderNames.MessageType, "unknown.identity")]
    [InlineData(MiniBusHeaderNames.MessageType, "")]
    [InlineData(MiniBusRecoverabilityHeaderNames.ImmediateAttempt, "-1")]
    [InlineData(MiniBusRecoverabilityHeaderNames.DelayedAttempt, "-1")]
    [InlineData(MiniBusRecoverabilityHeaderNames.ImmediateAttempt, "2147483648")]
    [InlineData(MiniBusRecoverabilityHeaderNames.DelayedAttempt, "bad")]
    [InlineData(MiniBusRecoverabilityHeaderNames.MaxDelayedAttempts, "")]
    [InlineData(MiniBusRecoverabilityHeaderNames.MaxImmediateAttempts, "-1")]
    [InlineData(MiniBusClaimCheckHeaderNames.Enabled, "invalid")]
    [InlineData(MiniBusClaimCheckHeaderNames.BlobName, "")]
    [InlineData(MiniBusClaimCheckHeaderNames.PayloadLength, "-2")]
    public async Task ProcessAsync_InvalidEnvelopeAuditsOnceBeforeDeadLetter(string key, string value)
    {
        using var activities = new RecordingActivityListener();
        var actions = new RecordingMessageActions();
        var audit = new RecordingAuditWriter { OnWrite = () => Assert.Equal(0, actions.SettlementAttempts) };
        var sender = new RecordingSender();
        var store = new RecordingClaimCheckPayloadStore();
        var serializer = new RecordingSerializer(new TestCommand(Guid.NewGuid()));
        var processor = CreateProcessor(serializer, services =>
        {
            services.AddSingleton<IMiniBusAuditWriter>(audit);
            services.AddSingleton<IMiniBusClaimCheckPayloadStore>(store);
            RegisterTransport(services, sender, routes => routes.MapCommand<TestCommand>("billing"));
        }, options =>
        {
            options.Audit.CaptureClaimCheckedBodies = true;
            options.Recoverability.ImmediateRetries = 2;
            options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1));
        });
        var properties = CreateClaimCheckProperties();
        properties[key] = value;
        properties["Private"] = "confidential";
        var message = CreateMessage(properties);

        await processor.ProcessAsync(message, actions);

        Assert.Same(message, actions.DeadLetteredMessage);
        Assert.Equal(RecoverabilityDecisionMaker.PermanentFailureDeadLetterReason, actions.DeadLetterReason);
        Assert.Equal(1, actions.SettlementAttempts);
        Assert.Single(activities.Activities);
        Assert.Empty(sender.Schedules);
        Assert.Empty(store.Reads);
        Assert.Null(serializer.DeserializedBody);
        var record = Assert.Single(audit.Records);
        Assert.Equal(MiniBusAuditProcessingOutcome.DeadLettered, record.Outcome);
        Assert.Equal("message-1", record.MessageId);
        Assert.Null(record.Body);
        Assert.Null(record.ClaimCheck);
        Assert.DoesNotContain("Private", record.Headers.Keys);
        Assert.Contains(MiniBusRecoverabilityHeaderNames.ExceptionType, record.RecoverabilityMetadata.Keys);
    }

    [Fact]
    public async Task ProcessAsync_MissingIdentityAndIdsCanBeAuditedButWriterFailurePreventsSettlement()
    {
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("private"));
        var audit = new RecordingAuditWriter();
        var actions = new RecordingMessageActions();
        MiniBusProcessor Processor(IMiniBusAuditWriter writer) => CreateProcessor(new ThrowingSerializer(),
            services => services.AddSingleton(writer),
            options => options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1)));

        await Processor(audit).ProcessAsync(message, actions);

        Assert.Same(message, actions.DeadLetteredMessage);
        var record = Assert.Single(audit.Records);
        Assert.Equal(record.AuditId, record.MessageId);
        Assert.Equal(record.MessageId, record.CorrelationId);
        Assert.Null(record.Body);

        var failed = new RecordingMessageActions();
        var error = new TimeoutException();
        var exception = await Assert.ThrowsAsync<MiniBusAuditWriteException>(() =>
            Processor(new RecordingAuditWriter { Exception = error }).ProcessAsync(message, failed));
        Assert.Same(error, exception.InnerException);
        Assert.Equal(0, failed.SettlementAttempts);
    }

    [Fact]
    public async Task ProcessAsync_PermanentFailurePropagatesWithoutSettlementOrDeadLetterPolicy()
    {
        var message = CreateMessage(new Dictionary<string, object>
        {
            [MiniBusRecoverabilityHeaderNames.DelayedAttempt] = "-1"
        });
        var processor = CreateProcessor(new ThrowingSerializer(), configureOptions: options =>
        {
            options.Recoverability.ImmediateRetries = 1;
            options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1));
            options.Recoverability.DeadLetterAfterRetriesExhausted = false;
        });
        var actions = new RecordingMessageActions();

        await Assert.ThrowsAsync<MiniBusInvalidRetryMetadataException>(() => processor.ProcessAsync(message));
        await Assert.ThrowsAsync<MiniBusInvalidRetryMetadataException>(() => processor.ProcessAsync(message, actions));
        Assert.Equal(0, actions.SettlementAttempts);
    }

    [Fact]
    public async Task ProcessAsync_StorageOutageUsesBudgetThenSingleDelayAndRedactsFailures()
    {
        using var activities = new RecordingActivityListener();
        var logs = new RecordingLoggerFactory();
        var audit = new RecordingAuditWriter();
        var sender = new RecordingSender();
        var store = new RecordingClaimCheckPayloadStore { Exception = new TimeoutException("private") };
        var processor = CreateProcessor(new ThrowingSerializer(), services =>
        {
            services.AddSingleton<ILoggerFactory>(logs);
            services.AddSingleton<IMiniBusAuditWriter>(audit);
            services.AddSingleton<IMiniBusClaimCheckPayloadStore>(store);
            RegisterTransport(services, sender, routes => routes.MapCommand<TestCommand>("billing"));
        }, options =>
        {
            options.Recoverability.ImmediateRetries = 4;
            options.Recoverability.ImmediateRetryBudget = new ImmediateRetryBudget(1, TimeSpan.FromMinutes(1));
            options.Recoverability.DelayedRetries.Add(TimeSpan.FromSeconds(5));
            options.Recoverability.RedactExceptionMessages = true;
            options.Audit.CaptureClaimCheckedBodies = true;
        });
        var message = CreateMessage(CreateClaimCheckProperties());
        var first = new RecordingMessageActions();

        await processor.ProcessAsync(message, first);

        Assert.Same(message, first.CompletedMessage);
        Assert.Equal(2, store.Reads.Count);
        var retry = Assert.Single(sender.Schedules).Message;
        Assert.Equal("1", retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.DelayedAttempt]);
        Assert.Equal("[REDACTED]", retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.ExceptionMessage]);
        var copy = ServiceBusModelFactory.ServiceBusReceivedMessage(body: retry.Body,
            messageId: retry.MessageId, properties: retry.ApplicationProperties);
        var last = new RecordingMessageActions();

        await processor.ProcessAsync(copy, last);

        Assert.Same(copy, last.DeadLetteredMessage);
        Assert.Equal(RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason, last.DeadLetterReason);
        Assert.Contains(nameof(TimeoutException), last.DeadLetterDescription);
        Assert.DoesNotContain("private", last.DeadLetterDescription);
        Assert.Single(sender.Schedules);
        Assert.Equal(3, store.Reads.Count);
        Assert.Equal(3, activities.Activities.Count);
        Assert.All(activities.Activities, activity =>
        {
            Assert.Null(GetTag(activity, MiniBusProcessingTraceTags.ExceptionMessage));
            Assert.DoesNotContain(activity.Events.SelectMany(e => e.Tags), t => t.Value?.ToString() == "private");
        });
        Assert.All(logs.Entries, entry => Assert.Null(entry.Exception));
        Assert.Equal(2, audit.Records.Count);
        Assert.All(audit.Records, record =>
        {
            Assert.Equal("[REDACTED]", record.RecoverabilityMetadata[MiniBusRecoverabilityHeaderNames.ExceptionMessage]);
            Assert.NotNull(record.ClaimCheck);
            Assert.Null(record.Body);
        });
    }

    [Fact]
    public async Task ProcessAsync_RedactsQueuedFailureAndCredentialsWithoutChangingHandlerHeaders()
    {
        var audit = new RecordingAuditWriter();
        var recorder = new HandlerRecorder();
        var processor = CreateProcessor(new RecordingSerializer(new TestCommand(Guid.NewGuid())), services =>
        {
            services.AddSingleton<IMiniBusAuditWriter>(audit);
            services.AddSingleton(recorder);
            services.AddSingleton<IHandleMessages<TestCommand>, RecordingCommandHandler>();
        }, options =>
        {
            options.Recoverability.RedactExceptionMessages = true;
            options.SensitiveHeaders.Add("Session-Token");
            options.Audit.CaptureInlineBodies = false;
        });
        var message = CreateMessage(new Dictionary<string, object>
        {
            [MiniBusHeaderNames.MessageType] = typeof(TestCommand).AssemblyQualifiedName!,
            [MiniBusRecoverabilityHeaderNames.ExceptionMessage] = "private",
            [MiniBusRecoverabilityHeaderNames.DelayedAttempt] = "1",
            ["COOKIE"] = "private",
            ["session-token"] = "private",
            ["Tenant"] = "tenant-a"
        });

        await processor.ProcessAsync(message, new RecordingMessageActions());

        var headers = Assert.Single(recorder.Invocations).Context.Headers;
        Assert.Equal("private", headers["session-token"]);
        Assert.Equal("private", headers["COOKIE"]);
        var record = Assert.Single(audit.Records);
        Assert.Null(record.Body);
        Assert.DoesNotContain("private", record.Headers.Values);
        Assert.DoesNotContain("private", record.RecoverabilityMetadata.Values);
        Assert.Equal("tenant-a", record.Headers["Tenant"]);
        Assert.Equal("1", record.RecoverabilityMetadata[MiniBusRecoverabilityHeaderNames.DelayedAttempt]);
    }
}
