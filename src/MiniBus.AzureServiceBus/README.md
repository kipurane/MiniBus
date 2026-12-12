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
routes.MapScheduledMessage<InvoicePaymentTimeout>("billing-timeouts");

services.AddSingleton(routes);
services.AddSingleton<AzureServiceBusMessageFactory>();
services.AddSingleton<AzureServiceBusTransportDispatcher>();
services.AddSingleton(_ => new ServiceBusClient(serviceBusConnectionString));
services.AddSingleton<IAzureServiceBusSender, AzureServiceBusSender>();
```

The Functions adapter registers `IAzureServiceBusDelayedRetryScheduler`. In a standalone host that uses the scheduler, register `AzureServiceBusDelayedRetryScheduler` for that interface explicitly.

Routes are explicit. A missing route fails dispatch instead of guessing a destination. Applications remain responsible for creating Azure Service Bus queues, topics, subscriptions, and any duplicate-detection settings they need.

**Delayed retry limitations.** Command and event mappings take priority over a scheduled route for the same type. A retry sent back to an event topic can reach all matching subscribers. Retry copies reuse the message ID, so [Service Bus duplicate detection](https://learn.microsoft.com/en-us/azure/service-bus-messaging/duplicate-detection) can discard a scheduled copy inside the deduplication window. Test retry delivery against the intended topology and settings.

The Billing Function App sample under `samples/MiniBus.Samples.Billing.FunctionApp` includes an emulator topology and registers `BillingSampleServiceBusSender`. Its sibling Inventory Function App under `samples/MiniBus.Samples.Inventory.FunctionApp` consumes the Billing workflow's `ReserveInventory` command from `inventory-queue`.

Opt-in live integration tests live under `tests/MiniBus.AzureServiceBus.IntegrationTests`. They require `MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS=true` plus `MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING` for a dedicated namespace with send, listen, and entity-management rights:

```bash
dotnet test tests/MiniBus.AzureServiceBus.IntegrationTests/MiniBus.AzureServiceBus.IntegrationTests.csproj \
  --filter Category=LiveAzureServiceBus
```

The suite creates isolated `minibus-live` entities, uses bounded waits, and performs best-effort cleanup. Missing opt-in or configuration skips live tests; failures after explicit enablement remain test failures. Credentials are not printed. See the integration test README for cost, troubleshooting, and stale-resource cleanup guidance.

Azure Functions source-generated trigger wrappers live in the optional `MiniBus.AzureFunctions.SourceGenerators` package. Automatic production topology provisioning and one-topic-per-event-type topology helpers remain future work.
