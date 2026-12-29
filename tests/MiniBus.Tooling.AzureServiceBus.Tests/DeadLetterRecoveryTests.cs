using System.Text.Json;
using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using MiniBus.Core.Headers;
using MiniBus.Core.Recoverability;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.AzureServiceBus.Tests;

public sealed class DeadLetterRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private readonly Client _client = new();
    private readonly Management _management = new();
    private readonly Clock _clock = new();
    private string? _actor = "operator";

    public void Dispose() => _directory.Delete(true);

    private IMiniBusDeadLetterRecovery Action(string? topic = null, string? retry = null) =>
        new AzureServiceBusDeadLetterRecovery(_client, _management, new DeadLetterRoute("billing", topic, retry),
            _directory.FullName, () => _actor, _clock);

    private IMiniBusDeadLetterRecoveryStatusReader Reader(string? topic = null, string? retry = null) =>
        (IMiniBusDeadLetterRecoveryStatusReader)Action(topic, retry);

    [Fact]
    public async Task GetStatus_AuthorizesEveryReadAndRejectsUnsafeIdsWithoutCreatingFiles()
    {
        var reader = Reader();
        var id = "recover-" + new string('A', 64);
        Assert.Equal(DeadLetterRecoveryStatus.Missing, await reader.GetStatusAsync(id));
        Assert.Empty(_directory.GetFiles());
        Assert.Null(_client.Source.Entity);
        Assert.Null(_client.Target);
        await Assert.ThrowsAsync<ArgumentException>(() => reader.GetStatusAsync("recover-" + new string('/', 64)));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.GetStatusAsync("../another"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.GetStatusAsync(id, new(true)));
        _actor = null;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reader.GetStatusAsync(id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reader.GetStatusAsync("../another"));
    }

    [Fact]
    public async Task GetStatus_DoesNotTrustLockedCorruptOrUnrelatedEvidence()
    {
        var action = Action("orders", "retry");
        var preview = (await action.PreviewAsync())!;
        await action.ResubmitAsync(preview, "repair", true);
        var id = preview.RecoveryId;
        var path = Path.Combine(_directory.FullName, id + ".jsonl");
        var original = Audit();
        Assert.Equal(DeadLetterRecoveryStatus.Completed, await Reader("orders", "retry").GetStatusAsync(id));
        Assert.Equal(DeadLetterRecoveryStatus.Unavailable, await Reader("orders", "other").GetStatusAsync(id));
        Assert.Equal(DeadLetterRecoveryStatus.Unavailable, await Reader("other", "retry").GetStatusAsync(id));
        Assert.Equal(original, Audit());
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(DeadLetterRecoveryStatus.Unavailable, await Reader("orders", "retry").GetStatusAsync(id));

        foreach (var invalid in new[] { "", original + "{", original.Replace(id, "different"),
            original.Replace("Sent", "Completed"), original.Replace("Completed", "Unexpected"),
            original.Replace("example.servicebus.windows.net", "other") })
        {
            await File.WriteAllTextAsync(path, invalid);
            Assert.Equal(DeadLetterRecoveryStatus.Unavailable, await Reader("orders", "retry").GetStatusAsync(id));
            Assert.Equal(invalid, Audit());
        }
        Assert.Single(_client.Sender.Messages);
        Assert.Equal(1, _client.Receiver.Receives);
        Assert.Equal(1, _client.Receiver.Completed);
    }

    [Fact]
    public async Task GetStatus_RejectsIncompleteAmbiguousOrChangedRecords()
    {
        var action = Action();
        var preview = (await action.PreviewAsync())!;
        await action.ResubmitAsync(preview, "repair", true);
        var path = Assert.Single(_directory.GetFiles()).FullName;
        var lines = await File.ReadAllLinesAsync(path);
        var last = lines[^1];
        foreach (var field in new[] { "Actor", "Reason", "At", "Preview", "Stage", "SequenceNumber", "Topic" })
        {
            lines[^1] = last.Replace($"\"{field}\":", "\"Removed\":");
            Assert.NotEqual(last, lines[^1]);
            await File.WriteAllLinesAsync(path, lines);
            Assert.Equal(DeadLetterRecoveryStatus.Unavailable, await Reader().GetStatusAsync(preview.RecoveryId));
        }

        foreach (var invalid in new[]
        {
            last.Replace("\"At\":", "\"At\":{},\"Other\":"),
            last.Replace("\"Stage\":", "\"Stage\":\"Sent\",\"Stage\":"),
            last.Replace("\"SequenceNumber\":1", "\"SequenceNumber\":2")
        })
        {
            Assert.NotEqual(last, invalid);
            lines[^1] = invalid;
            await File.WriteAllLinesAsync(path, lines);
            Assert.Equal(DeadLetterRecoveryStatus.Unavailable, await Reader().GetStatusAsync(preview.RecoveryId));
        }
    }

    private string Audit() => File.ReadAllText(Assert.Single(Directory.GetFiles(_directory.FullName)));

    [Theory]
    [InlineData(0, 5300)]
    [InlineData(5672, 65536)]
    [InlineData(5672, 5672)]
    public void LocalEmulator_RequiresDistinctValidPorts(int amqp, int management) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AzureServiceBusDeadLetterRecovery.ForLocalEmulator(
            amqp, management, new("inventory-queue"), _directory.FullName, () => _actor));

    [Fact]
    public void RecoveryClient_DisablesAutomaticRetries() =>
        Assert.Equal(0, AzureServiceBusDeadLetterRecovery.ClientOptions().RetryOptions.MaxRetries);

    [Theory]
    [InlineData(null)]
    [InlineData("order-A")]
    public async Task Resubmit_NormalizesConflictingSessionProperty(string? key)
    {
        _client.Receiver.Message = Delivery(sessionId: key, staleSession: true);
        var action = Action();
        var preview = Assert.IsType<DeadLetterPreview>(await action.PreviewAsync());
        await action.ResubmitAsync(preview, "INC-123", true);
        var sent = Assert.Single(_client.Sender.Messages);
        Assert.Equal(key, sent.SessionId);
        Assert.Equal(key != null, sent.ApplicationProperties.TryGetValue(MiniBusHeaderNames.SessionId, out var value));
        Assert.Equal(key, value);
    }

    [Theory]
    [InlineData(null, null, "billing")]
    [InlineData("orders", "billing-retry", "billing-retry")]
    public async Task Resubmit_SessionDestinationPreservesBrokerKeyAndInboxIdentity(
        string? topic, string? retry, string destination)
    {
        _management.RequiresSession = true;
        var key = new string('A', 128);
        _client.Receiver.Message = Delivery("original", "logical", "broker", key, staleSession: true);
        var action = Action(topic, retry);
        var preview = (await action.PreviewAsync())!;
        await action.ResubmitAsync(preview, "repair", true);

        Assert.Equal(destination, _client.Target);
        var sent = Assert.Single(_client.Sender.Messages);
        Assert.Equal(key, sent.SessionId);
        Assert.Equal(key, sent.ApplicationProperties[MiniBusHeaderNames.SessionId]);
        Assert.Equal("original", sent.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
        Assert.Equal(preview.RecoveryId, sent.MessageId);
        Assert.Equal(1, _client.Receiver.Completed);
        Assert.DoesNotContain(key, Audit());
    }

    [Fact]
    public async Task Resubmit_SessionDestinationRejectsInvalidLockedKeyDespiteApplicationKey()
    {
        _management.RequiresSession = true;
        foreach (var key in new[] { null, " ", new string('a', 129) })
        {
            _client.Receiver.Message = Delivery(sessionId: key, staleSession: true);
            var action = Action();
            var preview = (await action.PreviewAsync())!;
            await Assert.ThrowsAsync<InvalidOperationException>(() => action.ResubmitAsync(preview, "repair", true));
            Assert.Empty(_directory.GetFiles());
            Assert.Empty(_client.Sender.Messages);
            Assert.Equal(0, _client.Receiver.Completed);
        }
    }

    [Fact]
    public async Task Resubmit_CompetingSessionRecoveryAfterLockLossOnlyRetriesSettlement()
    {
        _management.RequiresSession = true;
        _client.Receiver.Message = Delivery(sessionId: "order-A");
        var first = Action();
        var second = Action();
        var preview = (await first.PreviewAsync())!;
        var competing = (await second.PreviewAsync())!;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Sender.Acknowledgement = gate.Task;
        _client.Receiver.LockLost = true;
        var pending = first.ResubmitAsync(preview, "repair", true);
        try
        {
            Assert.Single(_client.Sender.Messages);
            await Assert.ThrowsAsync<IOException>(() => second.ResubmitAsync(competing, "race", true));
            Assert.Single(_client.Sender.Messages);
            Assert.Equal(0, _client.Receiver.Completed);
        }
        finally
        {
            gate.SetResult();
        }

        var error = await Assert.ThrowsAsync<ServiceBusException>(() => pending);
        Assert.Equal(ServiceBusFailureReason.MessageLockLost, error.Reason);
        Assert.Equal(DeadLetterRecoveryStatus.CompletionUnknown, await Reader().GetStatusAsync(preview.RecoveryId));
        Assert.Single(_client.Sender.Messages);
        Assert.Equal(0, _client.Receiver.Completed);

        _client.Receiver.LockLost = false;
        _client.Receiver.Message = Delivery(sessionId: "order-A");
        var restarted = Action();
        await restarted.ResubmitAsync((await restarted.PreviewAsync())!, "resume", true);
        Assert.Single(_client.Sender.Messages);
        Assert.Equal(1, _client.Receiver.Completed);
        Assert.Equal(DeadLetterRecoveryStatus.Completed, await Reader().GetStatusAsync(preview.RecoveryId));
    }

    [Theory]
    [InlineData("original", "logical", "broker", "original")]
    [InlineData(null, "logical", "broker", "logical")]
    [InlineData(" ", "logical", "broker", "logical")]
    [InlineData(null, " ", "broker", "broker")]
    [InlineData(null, null, "broker", "broker")]
    public async Task Resubmit_PreservesInboxKeyAndSendsOnlyToFailedEndpoint(
        string? original, string? logical, string broker, string expected)
    {
        _client.Receiver.Message = Delivery(original, logical, broker, sessionId: "order-A");
        var action = Action("orders", "billing-retry");
        var preview = Assert.IsType<DeadLetterPreview>(await action.PreviewAsync());
        Assert.Empty(_client.Sender.Messages);
        Assert.Equal(0, _client.Receiver.Receives);
        Assert.Empty(_directory.GetFiles());

        await action.ResubmitAsync(preview, "INC-123", true);

        Assert.Equal(("orders", "billing"), _client.Source);
        Assert.Equal("billing-retry", _client.Target);
        var sent = Assert.Single(_client.Sender.Messages);
        Assert.Equal("order-A", sent.SessionId);
        Assert.Equal("private", sent.Body.ToString());
        Assert.Equal("order", sent.ApplicationProperties[MiniBusHeaderNames.MessageType]);
        Assert.DoesNotContain("DeadLetterErrorDescription", sent.ApplicationProperties.Keys);
        Assert.Equal(expected, sent.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId]);
        Assert.NotEqual(broker, sent.MessageId);
        Assert.Equal(preview.RecoveryId, sent.MessageId);
        Assert.Equal(sent.MessageId, sent.ApplicationProperties[MiniBusHeaderNames.MessageId]);
        Assert.Equal(1, _client.Receiver.Completed);
        Assert.Contains("Completed", Audit());
        Assert.Contains("INC-123", Audit());
        Assert.Contains("operator", Audit());
        Assert.DoesNotContain("private", Audit());
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.ResubmitAsync(preview, "again", true));
        Assert.Single(_client.Sender.Messages);
        Assert.Equal(1, _client.Receiver.Completed);
    }

    [Fact]
    public async Task Resubmit_RequiresAuthorizationFreshPreviewReasonAndConfirmation()
    {
        var action = Action();
        _actor = null;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => action.PreviewAsync());
        _actor = "operator";
        var preview = (await action.PreviewAsync())!;
        _actor = null;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => action.ResubmitAsync(preview, "fix", true));
        _actor = "operator";
        await Assert.ThrowsAsync<ArgumentException>(() => action.ResubmitAsync(preview, " ", true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.ResubmitAsync(preview, "fix", false));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            action.ResubmitAsync(preview with { SequenceNumber = 2 }, "fix", true));
        _clock.Now = preview.ExpiresAt;
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.ResubmitAsync(preview, "fix", true));
        Assert.Equal(0, _client.Receiver.Receives);
        Assert.Empty(_client.Sender.Messages);
    }

    [Fact]
    public async Task Resubmit_RejectsUnsafeRoutesMissingIdentityAndChangedHead()
    {
        Assert.Throws<ArgumentException>(() => Action("orders"));
        Assert.Throws<ArgumentException>(() => Action("orders", "ORDERS"));
        Assert.Throws<ArgumentException>(() => Action(null, "other"));
        var action = Action();
        _client.Receiver.Message = Delivery(null, null, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.PreviewAsync());
        _client.Receiver.Message = Delivery(42, "logical", "broker");
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.PreviewAsync());
        _client.Receiver.Message = Delivery();
        var preview = (await action.PreviewAsync())!;
        _management.Forward = "orders";
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.ResubmitAsync(preview, "fix", true));
        Assert.Equal(0, _client.Receiver.Receives);
        _management.Forward = null;
        _management.DeadLetterForward = "orders";
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.ResubmitAsync(preview, "fix", true));
        Assert.Equal(0, _client.Receiver.Receives);
        _management.DeadLetterForward = null;
        _client.Receiver.Message = Delivery(null, null, "different");
        await Assert.ThrowsAsync<InvalidOperationException>(() => action.ResubmitAsync(preview, "fix", true));
        Assert.Equal(1, _client.Receiver.Receives);
        Assert.Empty(_client.Sender.Messages);
        Assert.Equal(0, _client.Receiver.Completed);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Resubmit_AfterPartialFailureNeverResendsAcrossRestart(bool sendUnknown, bool requiresSession)
    {
        _management.RequiresSession = requiresSession;
        if (requiresSession) _client.Receiver.Message = Delivery(sessionId: "order-A");
        var action = Action();
        var preview = (await action.PreviewAsync())!;
        _client.Sender.Fail = sendUnknown;
        _client.Receiver.Fail = !sendUnknown;
        await Assert.ThrowsAsync<TimeoutException>(() => action.ResubmitAsync(preview, "repair", true));
        Assert.Equal("billing", _client.Target);
        Assert.Single(_client.Sender.Messages);
        Assert.Contains(sendUnknown ? "SendUnknown" : "CompletionUnknown", Audit());
        Assert.DoesNotContain("Completed", Audit());
        Assert.Equal(0, _client.Receiver.Completed);

        Assert.Equal(sendUnknown ? DeadLetterRecoveryStatus.SendUnknown : DeadLetterRecoveryStatus.CompletionUnknown,
            await Reader().GetStatusAsync(preview.RecoveryId));
        _clock.Now = _clock.Now.AddHours(1);
        _client.Sender.Fail = _client.Receiver.Fail = false;
        action = Action();
        preview = (await action.PreviewAsync())!;
        if (sendUnknown)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => action.ResubmitAsync(preview, "resume", true));
            Assert.Equal(0, _client.Receiver.Completed);
        }
        else
        {
            await action.ResubmitAsync(preview, "resume", true);
            Assert.Equal(1, _client.Receiver.Completed);
            Assert.Contains("Completed", Audit());
            Assert.Equal(DeadLetterRecoveryStatus.Completed, await Reader().GetStatusAsync(preview.RecoveryId));
        }
        Assert.Single(_client.Sender.Messages);
    }

    private string[] Stages() => Audit().Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("Stage").GetString()!).ToArray();

    [Fact]
    public async Task Resubmit_SenderDisposalFailureAfterAcknowledgementResumesSettlementOnly()
    {
        var action = Action();
        var preview = (await action.PreviewAsync())!;
        _client.Sender.FailDisposal = true;
        await Assert.ThrowsAsync<IOException>(() => action.ResubmitAsync(preview, "repair", true));
        Assert.Equal(["SendUnknown", "Sent"], Stages());
        Assert.Equal(DeadLetterRecoveryStatus.Sent, await Reader().GetStatusAsync(preview.RecoveryId));
        Assert.Single(_client.Sender.Messages);
        Assert.Equal(0, _client.Receiver.Completed);

        action = Action();
        preview = (await action.PreviewAsync())!;
        await action.ResubmitAsync(preview, "resume", true);
        Assert.Equal(["SendUnknown", "Sent", "CompletionUnknown", "Completed"], Stages());
        Assert.Single(_client.Sender.Messages);
        Assert.Equal(1, _client.Receiver.Completed);
    }

    [Fact]
    public async Task Resubmit_LockedJournalPreventsConcurrentSend()
    {
        var action = Action();
        var preview = (await action.PreviewAsync())!;
        var path = Path.Combine(_directory.FullName, preview.RecoveryId + ".jsonl");
        using var otherWorker = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAsync<IOException>(() => action.ResubmitAsync(preview, "repair", true));
        Assert.Empty(_client.Sender.Messages);
        Assert.Equal(0, _client.Receiver.Completed);
    }

    private static ServiceBusReceivedMessage Delivery(object? original = null, string? logical = null, string? broker = "id", string? sessionId = null, bool staleSession = false)
    {
        var properties = new Dictionary<string, object>
        {
            [MiniBusHeaderNames.MessageType] = "order",
            ["DeadLetterErrorDescription"] = "private"
        };
        if (staleSession) properties[MiniBusHeaderNames.SessionId] = "stale";
        if (original != null) properties[MiniBusRecoverabilityHeaderNames.OriginalMessageId] = original;
        if (logical != null) properties[MiniBusHeaderNames.MessageId] = logical;
        return ServiceBusModelFactory.ServiceBusReceivedMessage(BinaryData.FromString("private"), messageId: broker,
            sessionId: sessionId, sequenceNumber: 1, properties: properties, enqueuedTime: DateTimeOffset.UnixEpoch);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Management : ServiceBusAdministrationClient
    {
        public bool RequiresSession { get; set; }
        public string? DeadLetterForward { get; set; }
        public string? Forward { get; set; }
        public override Task<Response<QueueProperties>> GetQueueAsync(string name, CancellationToken cancellationToken = default)
            => Task.FromResult(Response.FromValue(ServiceBusModelFactory.QueueProperties(name,
                requiresSession: RequiresSession, lockDuration: TimeSpan.FromSeconds(30), maxSizeInMegabytes: 1024,
                defaultMessageTimeToLive: TimeSpan.FromDays(1), autoDeleteOnIdle: TimeSpan.FromHours(1),
                duplicateDetectionHistoryTimeWindow: TimeSpan.FromMinutes(10), maxDeliveryCount: 10,
                userMetadata: "", forwardTo: Forward, forwardDeadLetteredMessagesTo: DeadLetterForward), null!));
    }

    private sealed class Client : ServiceBusClient
    {
        public override string FullyQualifiedNamespace => "example.servicebus.windows.net";
        public Receiver Receiver { get; } = new();
        public Sender Sender { get; } = new();
        public (string? Topic, string Entity) Source { get; private set; }
        public string? Target { get; private set; }

        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options)
            => CreateReceiver(null!, queueName, options);

        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            Assert.Equal(SubQueue.DeadLetter, options.SubQueue);
            Assert.Equal(ServiceBusReceiveMode.PeekLock, options.ReceiveMode);
            Source = (topicName, subscriptionName);
            return Receiver;
        }

        public override ServiceBusSender CreateSender(string queueOrTopicName)
        {
            Target = queueOrTopicName;
            return Sender;
        }
    }

    private sealed class Receiver : ServiceBusReceiver
    {
        public ServiceBusReceivedMessage Message { get; set; } = Delivery();
        public bool LockLost { get; set; }
        public int Receives { get; private set; }
        public int Completed { get; private set; }
        public bool Fail { get; set; }

        public override Task<ServiceBusReceivedMessage> PeekMessageAsync(long? fromSequenceNumber = null,
            CancellationToken cancellationToken = default) => Task.FromResult(Message);

        public override Task<ServiceBusReceivedMessage> ReceiveMessageAsync(TimeSpan? maxWaitTime = null,
            CancellationToken cancellationToken = default)
        {
            Receives++;
            return Task.FromResult(Message);
        }

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new TimeoutException();
            if (LockLost) throw new ServiceBusException("expired", ServiceBusFailureReason.MessageLockLost);
            Completed++;
            return Task.CompletedTask;
        }

        public override ValueTask DisposeAsync() => default;
    }

    private sealed class Sender : ServiceBusSender
    {
        public bool Fail { get; set; }
        public Task Acknowledgement { get; set; } = Task.CompletedTask;
        public bool FailDisposal { get; set; }
        public List<ServiceBusMessage> Messages { get; } = [];

        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            if (Fail) throw new TimeoutException();
            return Acknowledgement;
        }

        public override ValueTask DisposeAsync() =>
            FailDisposal ? ValueTask.FromException(new IOException("sender disposal")) : default;
    }
}
