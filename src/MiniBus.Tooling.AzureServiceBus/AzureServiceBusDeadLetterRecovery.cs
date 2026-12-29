using System.Security.Cryptography;
using System.Text.Json;
using Azure.Core;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using MiniBus.Core.Headers;
using MiniBus.Core.Recoverability;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.AzureServiceBus;

public sealed record DeadLetterRoute(string Entity, string? Topic = null, string? RetryQueue = null);

public sealed class AzureServiceBusDeadLetterRecovery : IMiniBusDeadLetterRecovery,
    IMiniBusDeadLetterRecoveryStatusReader, IAsyncDisposable
{
    private readonly ServiceBusClient _client;
    private readonly ServiceBusAdministrationClient _management;
    private readonly string _entity;
    private readonly string? _topic;
    private readonly string _destination;
    private readonly string _journalDirectory;
    private readonly Func<string?> _authorizedActor;
    private readonly TimeProvider _clock;
    private DeadLetterPreview? _preview;

    public AzureServiceBusDeadLetterRecovery(string connectionString, DeadLetterRoute route,
        string journalDirectory, Func<string?> authorizedActor)
        : this(new ServiceBusClient(connectionString, ClientOptions()),
            new ServiceBusAdministrationClient(connectionString), route, journalDirectory, authorizedActor)
    {
    }

    public AzureServiceBusDeadLetterRecovery(string fullyQualifiedNamespace, TokenCredential credential,
        DeadLetterRoute route, string journalDirectory, Func<string?> authorizedActor)
        : this(new ServiceBusClient(fullyQualifiedNamespace, credential, ClientOptions()),
            new ServiceBusAdministrationClient(fullyQualifiedNamespace, credential), route, journalDirectory, authorizedActor)
    {
    }

    /// <summary>Use the two published loopback ports of one local Service Bus emulator.</summary>
    public static AzureServiceBusDeadLetterRecovery ForLocalEmulator(int amqpPort, int managementPort,
        DeadLetterRoute route, string journalDirectory, Func<string?> authorizedActor)
    {
        if (amqpPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(amqpPort));
        if (managementPort is < 1 or > 65535 || managementPort == amqpPort)
            throw new ArgumentOutOfRangeException(nameof(managementPort));

        static string Connection(int port) => $"Endpoint=sb://localhost:{port};" +
            "SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

        return new(new ServiceBusClient(Connection(amqpPort), ClientOptions()),
            new ServiceBusAdministrationClient(Connection(managementPort)), route, journalDirectory, authorizedActor);
    }

    // The journal must observe the first ambiguous send before any retry.
    internal static ServiceBusClientOptions ClientOptions() => new() { RetryOptions = { MaxRetries = 0 } };

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    internal AzureServiceBusDeadLetterRecovery(ServiceBusClient client, ServiceBusAdministrationClient management,
        DeadLetterRoute route, string journalDirectory, Func<string?> authorizedActor, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(authorizedActor);
        var (entity, topic, retryQueue) = route;
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentException.ThrowIfNullOrWhiteSpace(journalDirectory);
        if (topic is null ? retryQueue is not null :
            string.IsNullOrWhiteSpace(topic) || string.IsNullOrWhiteSpace(retryQueue)
            || topic.Equals(retryQueue, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Only a subscription requires a dedicated retry queue.");
        }

        _client = client;
        _management = management;
        _entity = entity;
        _topic = topic;
        _destination = retryQueue ?? entity;
        _journalDirectory = Path.GetFullPath(journalDirectory);
        _authorizedActor = authorizedActor;
        _clock = clock ?? TimeProvider.System;
    }

    public Task<DeadLetterRecoveryStatus> GetStatusAsync(string recoveryId, CancellationToken cancellationToken = default)
    {
        Authorize();
        cancellationToken.ThrowIfCancellationRequested();
        const string prefix = "recover-";
        if (recoveryId is null || recoveryId.Length != prefix.Length + 64 ||
            !recoveryId.StartsWith(prefix, StringComparison.Ordinal) ||
            recoveryId.AsSpan(prefix.Length).ContainsAnyExcept("0123456789ABCDEF"))
        {
            throw new ArgumentException("Expected a recovery ID from a preview.", nameof(recoveryId));
        }

        return RecoveryJournal.ReadStatusAsync(_journalDirectory, recoveryId, _client.FullyQualifiedNamespace,
            _entity, _topic, _destination, cancellationToken);
    }

    public async Task<DeadLetterPreview?> PreviewAsync(CancellationToken cancellationToken = default)
    {
        Authorize();
        _preview = null;
        await using var receiver = OpenReceiver();
        var message = await receiver.PeekMessageAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return _preview = message is null ? null : Describe(message, _clock.GetUtcNow().AddMinutes(5));
    }

    public async Task ResubmitAsync(DeadLetterPreview preview, string reason, bool confirmed,
        CancellationToken cancellationToken = default)
    {
        var actor = Authorize();
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ArgumentNullException.ThrowIfNull(preview);
        if (!confirmed || reason.Length > 256 || preview != _preview || preview.ExpiresAt <= _clock.GetUtcNow())
        {
            throw new InvalidOperationException("Confirm the current preview with a reason of at most 256 characters.");
        }

        var queue = (await _management.GetQueueAsync(_destination, cancellationToken).ConfigureAwait(false)).Value;
        if (!string.Equals(queue.Name, _destination, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(queue.ForwardTo)
            || !string.IsNullOrEmpty(queue.ForwardDeadLetteredMessagesTo))
        {
            throw new InvalidOperationException("Recovery requires a non-forwarding queue.");
        }

        await using var receiver = OpenReceiver();
        var message = await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        if (message is null || preview.ExpiresAt <= _clock.GetUtcNow() || Describe(message, preview.ExpiresAt) != preview)
        {
            throw new InvalidOperationException("Delivery changed or unavailable. Preview again.");
        }

        if (queue.RequiresSession && !MiniBusHeaderNames.IsValidSessionId(message.SessionId))
        {
            throw new InvalidOperationException("The destination requires a valid broker session ID.");
        }

        var replay = CreateReplay(message, preview.RecoveryId);
        using var journal = new RecoveryJournal(_journalDirectory, preview, actor, reason);
        if (!journal.Sent)
        {
            await using var sender = _client.CreateSender(_destination);
            cancellationToken.ThrowIfCancellationRequested();
            journal.Record(RecoveryStage.SendUnknown);
            await sender.SendMessageAsync(replay, cancellationToken).ConfigureAwait(false);
            journal.Record(RecoveryStage.Sent);
        }

        journal.Record(RecoveryStage.CompletionUnknown);
        await receiver.CompleteMessageAsync(message, cancellationToken).ConfigureAwait(false);
        journal.Record(RecoveryStage.Completed);
    }

    private string Authorize()
    {
        var actor = _authorizedActor();
        return string.IsNullOrWhiteSpace(actor) ? throw new UnauthorizedAccessException() : actor;
    }

    private ServiceBusReceiver OpenReceiver()
    {
        var options = new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter };
        return _topic is null
            ? _client.CreateReceiver(_entity, options)
            : _client.CreateReceiver(_topic, _entity, options);
    }

    private DeadLetterPreview Describe(ServiceBusReceivedMessage message, DateTimeOffset expiresAt)
    {
        var ns = _client.FullyQualifiedNamespace;
        var key = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Namespace = ns.ToUpperInvariant(), Entity = _entity.ToUpperInvariant(), Topic = _topic?.ToUpperInvariant(),
            message.SequenceNumber, message.EnqueuedTime, Original = OriginalId(message)
        });
        return new(ns, _entity, _topic, message.SequenceNumber, message.EnqueuedTime, _destination,
            "recover-" + Convert.ToHexString(SHA256.HashData(key)), expiresAt);
    }

    private static string OriginalId(ServiceBusReceivedMessage message)
    {
        var headers = new Dictionary<string, string>();
        foreach (var name in new[] { MiniBusRecoverabilityHeaderNames.OriginalMessageId, MiniBusHeaderNames.MessageId })
        {
            if (message.ApplicationProperties.TryGetValue(name, out var value))
            {
                headers[name] = value as string ?? throw new InvalidOperationException("Invalid identity header.");
            }
        }

        return MiniBusOriginalMessageId.Resolve(headers, message.MessageId)
            ?? throw new InvalidOperationException("Recovery requires a stable message identity.");
    }

    private static ServiceBusMessage CreateReplay(ServiceBusReceivedMessage source, string id)
    {
        var replay = new ServiceBusMessage(source.Body)
        {
            MessageId = id,
            SessionId = source.SessionId,
            CorrelationId = source.CorrelationId,
            Subject = source.Subject,
            ContentType = source.ContentType,
            ReplyTo = source.ReplyTo,
            ReplyToSessionId = source.ReplyToSessionId
        };
        foreach (var (key, value) in source.ApplicationProperties)
        {
            if (key is not (MiniBusHeaderNames.SessionId or "DeadLetterReason" or "DeadLetterErrorDescription"
                or MiniBusRecoverabilityHeaderNames.ExceptionType or MiniBusRecoverabilityHeaderNames.ExceptionMessage))
            {
                replay.ApplicationProperties[key] = value;
            }
        }

        if (source.SessionId is { } sessionId)
        {
            MiniBusHeaderNames.ValidateSessionId(sessionId);
            replay.ApplicationProperties[MiniBusHeaderNames.SessionId] = sessionId;
        }

        replay.ApplicationProperties[MiniBusHeaderNames.MessageId] = id;
        replay.ApplicationProperties[MiniBusRecoverabilityHeaderNames.OriginalMessageId] = OriginalId(source);
        return replay;
    }
}
