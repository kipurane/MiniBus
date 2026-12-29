# MiniBus.Tooling.AzureServiceBus

Read-only Azure Service Bus readers for MiniBus tooling. The inventory reader lists queues, topics, and subscriptions and reports broker-provided counts. The dead-letter reader peeks at selected message metadata in a queue or subscription DLQ.

The provider uses `Azure.Messaging.ServiceBus` and returns models from `MiniBus.Tooling.Core`. See the [CLI documentation](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Tooling.Cli) for configuration and examples.

Queue and subscription readers check the management response for each count field because the SDK maps missing counts to zero. A missing count stays null. Custom clients supplying typed pages without an HTTP response must supply accurate counts.

## Recover one dead-lettered message

Use a separate trusted operator host. Keep inspection credentials read-only. Supply one fully qualified namespace and credential, or a single namespace connection string. The action creates both SDK clients from that configuration and disables automatic messaging retries. Restrict receive to the source DLQ, send to the intended queue, and management reads to queue properties. Use a single recovery installation with a pre-created, access-controlled, persistent local journal directory supporting exclusive file locks. All operators must use that directory. Keep it through restarts and back it up.

Create one action per operator and route. Bind the route in trusted configuration. The authorization callback must check the current principal's recovery permission for that specific route on every call and return its audit ID or null. Never take that ID or destination from request input. Dispose the action after use.

```csharp
await using var action = new AzureServiceBusDeadLetterRecovery(
    fullyQualifiedNamespace, credential,
    new DeadLetterRoute("billing", "orders", "billing-retry"),
    journalDirectory, AuthorizedBillingOperator);

if (await action.PreviewAsync(token) is { } preview)
{
    var (reason, confirmed) = await AskOperatorAsync(preview, token);
    await action.ResubmitAsync(preview, reason, confirmed, token);
}
```

For queue recovery use `new DeadLetterRoute("billing")`. Subscription recovery requires a dedicated queue consumed only by the failed endpoint under its original inbox scope. Verify ownership and disable forwarding before use. The action checks queue properties and rejects forwarding of active or dead-lettered messages. Keep topology stable during execution. Use a cancellation deadline.

For a session-required queue or dedicated retry queue, the locked delivery must have a nonblank broker `SessionId` of at most 128 characters. Recovery replaces any stale `MiniBus.SessionId` with that key. An application header alone cannot supply it. The dead-letter receiver locks one message and does not own the active session. When replaying to the source queue, the message rejoins that session at a new position. Later business events may already have run.

For subscription recovery, the original subscription and dedicated retry queue have independent session locks. Their handlers can process the same key concurrently. If that is unsafe, pause the subscription consumer and let in-flight work finish before confirming replay. Resume it after the retry handler finishes. Alternatively, coordinate both consumers with a shared per-key lock. Check business ordering separately because neither approach restores the original position.

If the DLQ lock expires after acknowledgement, use the same journal to finish settlement without sending again.

Fix the cause first. Check contract compatibility, payload availability, inbox retention and business effects. Compare the preview sequence and enqueue time with inspection results. Supply a non-sensitive incident reference (1–256 characters) and explicitly confirm within five minutes. Only the next available delivery can be locked. A mismatch stops recovery and an unsettled lock may need to expire. No batch or topic replay is available.

The replacement keeps the payload and retry history. It copies application properties except `DeadLetterReason`, `DeadLetterErrorDescription`, `MiniBus.Exception.Type` and `MiniBus.Exception.Message`. It sets the broker and MiniBus message IDs to a deterministic recovery ID for transport duplicate detection. The original ID header preserves the inbox identity using the first nonblank original header, logical ID or broker ID. Enable broker duplicate detection and keep the inbox record throughout recovery. Neither protects effects outside their scope or retention window. Use business idempotency keys and reconcile external effects before proceeding.

### Local emulator

For an isolated development session use `AzureServiceBusDeadLetterRecovery.ForLocalEmulator(amqpPort, managementPort, route, journalDirectory, authorizedActor)`. Supply distinct published ports for AMQP and HTTP management on the same local emulator. The factory fixes the host to localhost and uses the emulator development key. It keeps the same queue checks, confirmation, journal and no-retry messaging policy.

### Reconcile interrupted recovery

Keep the preview's recovery ID. After restart, use the same route, namespace and journal directory. Pass only `IMiniBusDeadLetterRecoveryStatusReader` to inspection code and call `await reader.GetStatusAsync(recoveryId, cancellationToken)`. The provider checks the current actor on each lookup and returns a status without contacting the broker or exposing audit details.

`Missing` means the file was absent. `Unavailable` includes locked, empty, malformed and route-mismatched journals. Neither proves it is safe to send. A completed settlement still requires separate evidence of business success.

For a detailed audit, review the JSON lines file named for the recovery ID. Each entry includes UTC time, preview, actor, reason and stage. A send acknowledgement does not prove handler success.

- **SendUnknown** means a send might have reached the broker. Further sends are blocked. Check destination, inbox and downstream effects before any manual intervention. Preserve the journal.
- **Sent** or **CompletionUnknown** means the send was acknowledged. If the same delivery remains, preview and confirm again to finish settlement only. If absent, reconcile with broker and processing records.
- **Completed** means settlement returned successfully. Further attempts for this delivery are blocked, even if client disposal fails.

If an audit write fails, stop and investigate the last durable entry. Treat corrupt or missing records after storage loss as unknown. Never clear a journal to force a retry.
