# MiniBus.AzureServiceBus

The message factory uses the registered `MiniBusMessageIdentityRegistry` for wire identities. Pass the shared registry explicitly when constructing transport services outside dependency injection. See the root README for stable identity rollout guidance.

`MiniBus.AzureServiceBus` provides Azure Service Bus transport support for MiniBus.

When claim-check is enabled, prepare fresh messages through `AzureServiceBusMessageFactory.CreateMessageAsync`. The synchronous object overload of `CreateMessage` now throws `InvalidOperationException` for this configuration, including below-threshold payloads. Stored bodies use the `BinaryData` overload, which preserves their recorded identity and claim-check headers.


It includes:

- `AzureServiceBusTransportRoutes` for explicit command, event, and scheduled-message destinations.
- `AzureServiceBusMessageFactory` for MiniBus envelope and header mapping.
- `AzureServiceBusTransportDispatcher` for MiniBus outgoing `Send`, `Publish`, and `Schedule` operations.
- `AzureServiceBusDelayedRetryScheduler` for Azure Service Bus scheduled-message retry copies.

This package depends on `MiniBus.Core` and `Azure.Messaging.ServiceBus`. It is usually used with `MiniBus.AzureFunctions` for Azure Functions isolated worker processing.

```csharp
services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();

var routes = new AzureServiceBusTransportRoutes();
routes.MapCommand<CreateInvoice>("billing-queue");
routes.MapCommand<SendInvoiceReceipt>("billing-receipts");
routes.MapEvent<InvoiceCreated>("domain-events");
routes.MapDelayedRetry<InvoiceCreated>("billing-queue");
routes.MapScheduledMessage<InvoicePaymentTimeout>("billing-timeouts");

services.AddSingleton(routes);
services.AddSingleton<AzureServiceBusMessageFactory>();
services.AddSingleton<AzureServiceBusTransportDispatcher>();
services.AddSingleton(_ => new ServiceBusClient(serviceBusConnectionString));
services.AddSingleton<IAzureServiceBusSender, AzureServiceBusSender>();
```

The Functions adapter registers `IAzureServiceBusDelayedRetryScheduler`. In a standalone host that uses the scheduler, register `AzureServiceBusDelayedRetryScheduler` for that interface explicitly.

Routes are explicit. A missing route fails dispatch instead of guessing a destination. Applications remain responsible for creating Azure Service Bus queues, topics, subscriptions, and any duplicate-detection settings they need.

### Message identity and replay

For a new handler send, publish or schedule, MiniBus copies the correlation, session and safe application headers. The current delivery ID becomes the cause. Each call snapshots its own body and gets a fresh direct ID or a deterministic SQL outbox ID. When dispatch repeats, the stored outgoing ID overrides the serialized message ID. Replay reuses the saved bytes and any claim-check reference without uploading the payload again.

A delayed retry copies the body and recovery headers and sets an attempt-specific ID. Before replacing the ID, both the Functions processor and the standalone scheduler take the first nonblank value in this order.

1. `MiniBus.CorrelationId`
2. Broker correlation ID
3. `MiniBus.OriginalMessageId`
4. `MiniBus.MessageId`
5. Broker message ID

The scheduler requires one of the last three values to identify the original delivery, even when correlation is supplied.

### Delayed retry queues

Configure routes separately for each receiving endpoint. For every event it retries, use `MapDelayedRetry<TEvent>` with a queue only that endpoint consumes. The example uses Billing's existing input queue. Ensure the queue trigger passes events to the same processor. The scheduler rejects a missing event retry mapping or a destination registered as a publish topic. The application owns the broker topology.

An explicit retry queue takes priority for retries only. Commands otherwise use their command queue and plain scheduled messages use their scheduled destination. Publishing and ordinary event scheduling still use the topic.

Each delayed copy has a new Service Bus `MessageId` and matching `MiniBus.MessageId`. The ID is stable for the queue name, original logical ID and delayed attempt number, even if the due time changes. Standalone callers should pass the recoverability decision headers. A missing delayed attempt defaults to one. [Broker duplicate detection](https://learn.microsoft.com/en-us/azure/service-bus-messaging/duplicate-detection) can suppress a repeated schedule within its window. Use an inbox and idempotent handlers to tolerate later redelivery.

The Billing Function App sample under `samples/MiniBus.Samples.Billing.FunctionApp` includes an emulator topology and registers `BillingSampleServiceBusSender`. Its sibling Inventory Function App under `samples/MiniBus.Samples.Inventory.FunctionApp` consumes the Billing workflow's `ReserveInventory` command from `inventory-queue`.

Opt-in live integration tests live under `tests/MiniBus.AzureServiceBus.IntegrationTests`. They require `MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS=true` plus `MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING` for a dedicated namespace with send, listen, and entity-management rights:

```bash
dotnet test tests/MiniBus.AzureServiceBus.IntegrationTests/MiniBus.AzureServiceBus.IntegrationTests.csproj \
  --filter Category=LiveAzureServiceBus
```

The suite creates isolated `minibus-live` entities, uses bounded waits, and performs best-effort cleanup. Missing opt-in or configuration skips live tests; failures after explicit enablement remain test failures. Credentials are not printed. See the integration test README for cost, troubleshooting, and stale-resource cleanup guidance.

Azure Functions source-generated trigger wrappers live in the optional `MiniBus.AzureFunctions.SourceGenerators` package. Automatic production topology provisioning and one-topic-per-event-type topology helpers remain future work.

## Service Bus sessions

Pass `MiniBusHeaderNames.SessionId` in dispatcher headers to group deliveries by business key. Configure matching queues, subscriptions and Functions listeners using the [sessions guide](https://github.com/kipurane/MiniBus/blob/main/docs/scaling-on-azure.md#service-bus-sessions). A session lock covers one entity. Keep message IDs unique across sessions. Configure `routes.RequireSession(destination)` on producers and dispatchers to block keyless sends, schedules, retries and outbox replay. Drain or isolate old outbox rows before changing destination mappings.
