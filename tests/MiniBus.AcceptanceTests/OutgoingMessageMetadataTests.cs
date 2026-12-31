using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.Dispatching;
using MiniBus.AzureServiceBus.Routing;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.ClaimCheck;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;
using MiniBus.Persistence.Sql.DependencyInjection;
using static MiniBus.AcceptanceTests.ReferenceSolutionAcceptanceTests;

namespace MiniBus.AcceptanceTests;

public sealed class OutgoingMessageMetadataTests
{
    private static readonly Child LargeChild = new(new string('x', 256));

    [Fact]
    public async Task ProcessAsync_ClaimCheckedRetryProducesIndependentDirectMessages()
    {
        var sender = new RecordingServiceBusSender();
        var receiver = new Receiver();
        using var provider = CreateServices(sender, receiver)
            .AddSingleton<IHandleMessages<Parent>, ParentHandler>()
            .BuildServiceProvider();
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var parent = await CreateRetriedParentAsync(provider);

        await processor.ProcessAsync(parent);

        var timeout = Assert.Single(sender.Schedules);
        Assert.Equal("timeouts", timeout.Destination);
        var children = sender.Sends.Select(s => s.Message).Append(timeout.Message).ToArray();
        Assert.Equal(4, children.Select(c => c.MessageId).Distinct().Count());
        foreach (var child in children)
        {
            AssertChildHeaders(child, parent);
            await processor.ProcessAsync(ToReceivedMessage(child));
        }
        AssertReceived(receiver);
    }

    private sealed record MutableCommand(List<string> Values) : ICommand;
    private sealed record MutableEvent(List<string> Values) : IEvent;
    private static readonly DateTimeOffset Due = DateTimeOffset.UnixEpoch.AddYears(80);

    private sealed class MutatingHandler : IHandleMessages<Parent>
    {
        public async Task Handle(Parent message, MiniBusContext context, CancellationToken token)
        {
            var values = new List<string> { "first" };
            var command = new MutableCommand(values);
            await context.Send(command, token);
            values[0] = LargeChild.Value;
            await context.Publish(new MutableEvent(values), token);
            values[0] = "scheduled";
            await context.Schedule(command, Due, token);
            values.Clear();
        }
    }

    [Fact]
    public Task ProcessAsync_DirectDispatchSnapshotsMutablePayloads() => VerifySnapshotsAsync(null);

    internal static async Task VerifySnapshotsAsync(SqlBackedReferenceSolutionAcceptanceTests.SqlServerTestDatabase? database)
    {
        var sender = new RecordingServiceBusSender();
        var services = CreateServices(sender, new Receiver())
            .AddSingleton<IHandleMessages<Parent>, MutatingHandler>();
        if (database is not null)
        {
            services.AddSingleton<MiniBus.Core.Persistence.IMiniBusOutboxDispatcher>(sp => sp.GetRequiredService<AzureServiceBusTransportDispatcher>())
                .AddMiniBusSqlPersistence(database.ConnectionString, options => options.SchemaName = database.SchemaName);
        }

        using var provider = services.BuildServiceProvider();
        var routes = provider.GetRequiredService<AzureServiceBusTransportRoutes>();
        routes.MapCommand<MutableCommand>("children");
        routes.MapScheduledMessage<MutableCommand>("timeouts");
        routes.MapEvent<MutableEvent>("events");
        var parent = await CreateRetriedParentAsync(provider, includeCorrelation: false);
        Assert.Null(parent.CorrelationId);
        Assert.DoesNotContain(MiniBusHeaderNames.CorrelationId, parent.ApplicationProperties.Keys);
        await provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(parent);
        if (database is not null)
        {
            Assert.Empty(sender.Sends);
            Assert.Empty(sender.Schedules);
            Assert.Equal(3, await provider.GetRequiredService<SqlMiniBusOutboxDispatcher>().DispatchPendingAsync());
        }

        var messages = sender.Sends.Select(s => s.Message).Concat(sender.Schedules.Select(s => s.Message)).ToArray();
        Assert.Equal(3, messages.Length);
        Assert.Equal(3, messages.Select(m => m.MessageId).Distinct().Count());
        foreach (var message in messages)
        {
            AssertChildHeaders(message, parent);
        }

        var sent = Assert.Single(sender.Sends, s => s.Destination == "children").Message;
        Assert.Equal("first", Assert.Single(sent.Body.ToObjectFromJson<MutableCommand>(System.Text.Json.JsonSerializerOptions.Web)!.Values));
        var published = Assert.Single(sender.Sends, s => s.Destination == "events").Message;
        var reference = MiniBusClaimCheckReferenceReader.Read(AzureServiceBusHeaderMapper.ReadHeaders(ToReceivedMessage(published)));
        var payload = await provider.GetRequiredService<IMiniBusClaimCheckPayloadStore>().ReadAsync(reference);
        Assert.Equal(LargeChild.Value, Assert.Single(payload.ToObjectFromJson<MutableEvent>(System.Text.Json.JsonSerializerOptions.Web)!.Values));
        var schedule = Assert.Single(sender.Schedules);
        Assert.Equal(Due, schedule.ScheduledEnqueueTime);
        Assert.Equal("scheduled", Assert.Single(schedule.Message.Body.ToObjectFromJson<MutableCommand>(System.Text.Json.JsonSerializerOptions.Web)!.Values));
    }

    internal static async Task VerifySqlReplayAsync(SqlBackedReferenceSolutionAcceptanceTests.SqlServerTestDatabase database)
    {
        var sender = new RecordingServiceBusSender();
        var receiver = new Receiver();
        using var provider = CreateServices(sender, receiver, redact: true)
            .AddSingleton<IHandleMessages<Parent>, ParentHandler>()
            .AddMiniBusSqlPersistence(database.ConnectionString, options => options.SchemaName = database.SchemaName)
            .BuildServiceProvider();
        var processor = provider.GetRequiredService<MiniBusProcessor>();
        var parent = await CreateRetriedParentAsync(provider);
        await processor.ProcessAsync(parent);
        var snapshot = Assert.Single(await database.QueryStringsAsync($"SELECT HeadersJson FROM {database.InboxTableName}"));
        Assert.Contains("tenant-a", snapshot);
        Assert.DoesNotContain("private details", snapshot);
        Assert.DoesNotContain("credential", snapshot);
        Assert.Empty(sender.Sends);
        Assert.Empty(sender.Schedules);

        var store = provider.GetRequiredService<ISqlMiniBusOutboxStore>();
        var dispatcher = provider.GetRequiredService<AzureServiceBusTransportDispatcher>();
        var operations = await store.ClaimPendingAsync(10);
        Assert.Equal(4, operations.Count);
        Assert.Equal(4, operations.Select(o => o.OutgoingMessageId).Distinct().Count());
        var payloadStore = Assert.IsType<PayloadStore>(provider.GetRequiredService<IMiniBusClaimCheckPayloadStore>());
        Assert.Equal(2, payloadStore.WriteCount);
        foreach (var operation in operations)
        {
            // Simulate a lost acknowledgement after the broker accepted the message.
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var before = Dispatched().Count();
                await dispatcher.DispatchAsync(operation);

                var deliveries = Dispatched().ToArray();
                Assert.Equal(before + 1, deliveries.Length);
                Assert.Equal(2, payloadStore.WriteCount);
                var copies = deliveries.Where(message => message.MessageId == operation.OutgoingMessageId).ToArray();
                Assert.Equal(attempt, copies.Length);
                var copy = copies[^1];
                Assert.Equal(operation.Body.ToArray(), copy.Body.ToArray());
                if (operation.Headers.TryGetValue(MiniBusClaimCheckHeaderNames.PayloadId, out var payloadId))
                {
                    Assert.Equal(payloadId, copy.ApplicationProperties[MiniBusClaimCheckHeaderNames.PayloadId]);
                }

                AssertChildHeaders(copy, parent);
                await processor.ProcessAsync(ToReceivedMessage(copy));
            }
        }

        Assert.Equal(2, sender.Schedules.Count);
        AssertReceived(receiver);
        var inboxIds = await database.QueryStringsAsync($"SELECT MessageId FROM {database.InboxTableName}");
        Assert.Equal(operations.Select(o => o.OutgoingMessageId).Append("original").Order(), inboxIds.Order());

        IEnumerable<ServiceBusMessage> Dispatched() =>
            sender.Sends.Select(s => s.Message).Concat(sender.Schedules.Select(s => s.Message));
    }

    [Fact]
    public async Task ProcessAsync_FailureAfterSendPreservesRetryBodyAndRecoveryHeaders()
    {
        var sender = new RecordingServiceBusSender();
        var services = CreateServices(sender, new Receiver());
        services.AddSingleton<IHandleMessages<Parent>, FailingHandler>();
        using var provider = services.BuildServiceProvider();
        var parent = await CreateRetriedParentAsync(provider);
        var actions = new RecordingMessageActions();

        await provider.GetRequiredService<MiniBusProcessor>().ProcessAsync(parent, actions);

        Assert.Same(parent, actions.CompletedMessage);
        AssertChildHeaders(Assert.Single(sender.Sends).Message, parent);
        var retry = Assert.Single(sender.Schedules).Message;
        Assert.Equal(parent.Body.ToArray(), retry.Body.ToArray());
        Assert.Equal(parent.CorrelationId, retry.CorrelationId);
        Assert.Equal(parent.ApplicationProperties[MiniBusClaimCheckHeaderNames.PayloadId],
            retry.ApplicationProperties[MiniBusClaimCheckHeaderNames.PayloadId]);
        Assert.Equal("original", retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
        Assert.Equal("2", retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.DelayedAttempt]);
        Assert.Equal("credential", retry.ApplicationProperties["aUtHoRiZaTiOn"]);
        Assert.Equal("credential", retry.ApplicationProperties["session-token"]);
        Assert.Equal("failed after send", retry.ApplicationProperties[MiniBusRecoverabilityHeaderNames.ExceptionMessage]);
    }

    private static void AssertChildHeaders(ServiceBusMessage child, ServiceBusReceivedMessage parent)
    {
        var headers = child.ApplicationProperties;
        Assert.NotEqual(parent.MessageId, child.MessageId);
        Assert.NotEqual("original", child.MessageId);
        Assert.Equal(child.MessageId, headers[MiniBusHeaderNames.MessageId]);
        Assert.Equal(parent.MessageId, headers[MiniBusHeaderNames.CausationId]);
        Assert.Equal(parent.CorrelationId ?? "original", child.CorrelationId);
        Assert.Equal(parent.CorrelationId ?? "original", headers[MiniBusHeaderNames.CorrelationId]);
        Assert.Equal("tenant-a", headers["Tenant"]);
        Assert.DoesNotContain("aUtHoRiZaTiOn", headers.Keys);
        Assert.DoesNotContain("session-token", headers.Keys);
        Assert.DoesNotContain("minibus.exception.message", headers.Keys);
        Assert.Equal("application/json", child.ContentType);
        Assert.Equal(child.Subject, headers[MiniBusHeaderNames.EnclosedMessageTypes]);
        Assert.DoesNotContain(MiniBusRecoverabilityHeaderNames.OriginalMessageId, headers.Keys);
        Assert.DoesNotContain(headers.Keys, key => key.StartsWith("MiniBus.Retry.", StringComparison.Ordinal)
            || key.StartsWith("MiniBus.Exception.", StringComparison.Ordinal));
        Assert.DoesNotContain(MiniBusClaimCheckHeaderNames.ExpiresUtc, headers.Keys);
        if (headers.ContainsKey(MiniBusClaimCheckHeaderNames.Enabled))
        {
            Assert.NotEqual(parent.ApplicationProperties[MiniBusClaimCheckHeaderNames.PayloadId],
                headers[MiniBusClaimCheckHeaderNames.PayloadId]);
        }
        else
        {
            Assert.DoesNotContain(headers.Keys, key => key.StartsWith("MiniBus.ClaimCheck.", StringComparison.Ordinal));
        }
    }

    private static void AssertReceived(Receiver receiver)
    {
        Assert.Equal(4, receiver.Messages.Count);
        Assert.Contains(new Child("small"), receiver.Messages);
        Assert.Contains(LargeChild, receiver.Messages);
        Assert.Contains(new Published("event"), receiver.Messages);
        Assert.Contains(new Timeout("timeout"), receiver.Messages);
    }

    private static ServiceCollection CreateServices(RecordingServiceBusSender sender, Receiver receiver, bool redact = false)
    {
        var routes = new AzureServiceBusTransportRoutes();
        routes.MapCommand<Parent>("parent");
        routes.MapCommand<Child>("children");
        routes.MapEvent<Published>("events");
        routes.MapScheduledMessage<Timeout>("timeouts");

        var services = new ServiceCollection();
        services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
        services.AddSingleton(new MiniBusClaimCheckOptions { Enabled = true, PayloadThresholdBytes = 100 });
        services.AddSingleton<IMiniBusClaimCheckPayloadStore, PayloadStore>();
        services.AddSingleton(routes);
        services.AddSingleton<IAzureServiceBusSender>(sender);
        services.AddSingleton<AzureServiceBusMessageFactory>();
        services.AddSingleton<AzureServiceBusTransportDispatcher>();
        services.AddSingleton<IHandleMessages<Child>>(receiver);
        services.AddSingleton<IHandleMessages<Published>>(receiver);
        services.AddSingleton<IHandleMessages<Timeout>>(receiver);
        services.AddMiniBusAzureFunctions(options =>
        {
            options.Recoverability.RedactExceptionMessages = redact;
            options.SensitiveHeaders.Add("Session-Token");
            options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1));
            options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(2));
        });
        return services;
    }

    private static async Task<ServiceBusReceivedMessage> CreateRetriedParentAsync(IServiceProvider provider, bool includeCorrelation = true)
    {
        var factory = provider.GetRequiredService<AzureServiceBusMessageFactory>();
        var headers = new Dictionary<string, string>
        {
            [MiniBusHeaderNames.MessageId] = "retry",
            [MiniBusHeaderNames.CausationId] = "previous",
            [MiniBusHeaderNames.ContentType] = "application/vnd.parent+json",
            [MiniBusRecoverabilityHeaderNames.OriginalMessageId] = "original",
            [MiniBusRecoverabilityHeaderNames.DelayedAttempt] = "1",
            [MiniBusRecoverabilityHeaderNames.ImmediateAttempt] = "0",
            [MiniBusRecoverabilityHeaderNames.MaxDelayedAttempts] = "2",
            [MiniBusRecoverabilityHeaderNames.MaxImmediateAttempts] = "3",
            [MiniBusRecoverabilityHeaderNames.ExceptionType] = "TimeoutException",
            [MiniBusRecoverabilityHeaderNames.ExceptionMessage] = "private details",
            [MiniBusClaimCheckHeaderNames.ExpiresUtc] = DateTimeOffset.UtcNow.AddDays(1).ToString("O"),
            ["aUtHoRiZaTiOn"] = "credential",
            ["session-token"] = "credential",
            ["minibus.exception.message"] = "private details",
            ["Tenant"] = "tenant-a"
        };
        if (includeCorrelation)
        {
            headers[MiniBusHeaderNames.CorrelationId] = "workflow";
        }

        var message = await factory.CreateMessageAsync(new Parent(new string('p', 256)), typeof(Parent), headers);
        return ToReceivedMessage(message);
    }

    private sealed record Parent(string Value) : ICommand;
    private sealed record Child(string Value) : ICommand;
    private sealed record Published(string Value) : IEvent;
    private sealed record Timeout(string Value) : IMessage;

    private sealed class FailingHandler : IHandleMessages<Parent>
    {
        public async Task Handle(Parent message, MiniBusContext context, CancellationToken cancellationToken)
        {
            await context.Send(new Child("small"), cancellationToken);
            throw new InvalidOperationException("failed after send");
        }
    }

    private sealed class ParentHandler : IHandleMessages<Parent>
    {
        public async Task Handle(Parent message, MiniBusContext context, CancellationToken cancellationToken)
        {
            await context.Send(new Child("small"), cancellationToken);
            await context.Send(LargeChild, cancellationToken);
            await context.Publish(new Published("event"), cancellationToken);
            await context.Schedule(new Timeout("timeout"), DateTimeOffset.UtcNow.AddHours(1), cancellationToken);
        }
    }

    private sealed class Receiver : IHandleMessages<IMessage>
    {
        public List<IMessage> Messages { get; } = [];

        public Task Handle(IMessage message, MiniBusContext context, CancellationToken cancellationToken)
        {
            Assert.Equal(LargeChild.Equals(message), MiniBusClaimCheckReferenceReader.IsClaimChecked(context.Headers));
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class PayloadStore : IMiniBusClaimCheckPayloadStore
    {
        private readonly Dictionary<string, BinaryData> _payloads = new();

        public int WriteCount => _payloads.Count;

        public Task<MiniBusClaimCheckPayloadReference> WriteAsync(BinaryData payload,
            MiniBusClaimCheckPayloadWriteOptions? options = null, CancellationToken cancellationToken = default)
        {
            var id = Guid.NewGuid().ToString("N");
            _payloads.Add(id, payload);
            return Task.FromResult(new MiniBusClaimCheckPayloadReference(
                MiniBusClaimCheckProviderNames.AzureBlobStorage, "payloads", id, id,
                payload.ToMemory().Length, options?.ContentType, DateTimeOffset.UtcNow, null));
        }

        public Task<BinaryData> ReadAsync(MiniBusClaimCheckPayloadReference reference,
            CancellationToken cancellationToken = default) => Task.FromResult(_payloads[reference.PayloadId]);
    }
}
