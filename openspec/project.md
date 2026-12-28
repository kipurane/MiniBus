# MiniBus — Project Architecture and Implementation Context

## 1. Project summary

**Project name:** MiniBus  
**Primary language:** C#  
**Primary runtime target:** .NET 10, with `LangVersion=latest` where project files opt in  
**Primary hosting model:** Azure Functions isolated worker  
**Primary transport:** Azure Service Bus  
**Current persistence options:** SQL Server / Azure SQL, Azure Blob Storage<br>
**Development style:** OpenSpec-driven implementation with GitHub Copilot

MiniBus is a lightweight message-processing framework that mimics common patterns from similar message bus frameworks. It is not intended to be a full clone of any existing product. The goal is to provide a small, Azure-native framework for message-driven .NET applications running on Azure Functions with Azure Service Bus.

The framework should hide repetitive messaging infrastructure concerns while keeping the application code simple, testable, and explicit.

MiniBus should provide:

- Message contracts for commands, events, and generic messages.
- Handler discovery and execution.
- Azure Service Bus send and publish support.
- Azure Functions trigger adapter.
- Message headers, correlation, and causation.
- Recoverability with immediate retries, delayed retries, and dead-lettering.
- SQL-backed inbox and outbox for production reliability.
- Optional saga/state-machine support, with core abstractions before production persistence.
- Optional Azure Storage support for large payloads and low-cost metadata.
- Observability through structured logging and OpenTelemetry-friendly activities.
- Roslyn analyzers, source-generated Function wrappers, project templates, and handler testing helpers.

---

## 2. Design intent

MiniBus should mimic the spirit of common message-processing frameworks, especially:

- Endpoint-oriented architecture.
- Handler-based message processing.
- Command/event distinction.
- Explicit routing.
- Durable pub/sub.
- Reliable processing with retry and dead-letter behavior.
- Idempotent processing.
- Outbox-based consistency.
- Saga-style long-running workflows.
- Testable business handlers independent of transport details.

MiniBus should avoid becoming a large enterprise service bus product. It should remain small enough that a developer can understand the full framework internals.

---

## 3. Core architectural principle

Azure Functions should be treated as a **thin transport adapter**.

Business handlers should not directly depend on:

- `ServiceBusReceivedMessage`
- `ServiceBusMessageActions`
- Azure Functions binding attributes
- Function execution context
- Azure SDK transport concerns

The normal path with message actions is shown below. See [processing details](#12-processing-pipeline) for failure and duplicate handling.

```text
Function trigger → adapter → MiniBusProcessor
  → map headers → optional SQL inbox reservation
  → validate metadata → resolve type and payload → deserialize
  → handlers → optional sagas
       direct sends run here, or outgoing operations accumulate in memory
  → optional SQL commit of inbox, saga state and outbox
       committed rows become available to an independent dispatcher
  → optional audit → settle the incoming message
```

---

## 4. High-level architecture

```text
┌─────────────────────────────────────────────────────────────┐
│ Azure Function App                                          │
│                                                             │
│  ┌───────────────────────────────────────────────────────┐  │
│  │ Service Bus Trigger Function                          │  │
│  │ - Queue trigger                                       │  │
│  │ - Topic subscription trigger                          │  │
│  └───────────────────────────┬───────────────────────────┘  │
│                              │                              │
│                              ▼                              │
│  ┌───────────────────────────────────────────────────────┐  │
│  │ MiniBus.AzureFunctions                                │  │
│  │ - Converts ServiceBusReceivedMessage to MiniBus input │  │
│  │ - Handles Function-specific settlement                │  │
│  └───────────────────────────┬───────────────────────────┘  │
│                              │                              │
│                              ▼                              │
│  ┌───────────────────────────────────────────────────────┐  │
│  │ MiniBus.Core                                          │  │
│  │ - Message context                                     │  │
│  │ - Handler invocation                                  │  │
│  │ - Pipeline behaviors                                  │  │
│  │ - Routing                                             │  │
│  │ - Serialization                                       │  │
│  │ - Recoverability model                                │  │
│  └───────────────────────────┬───────────────────────────┘  │
│                              │                              │
│        ┌─────────────────────┼─────────────────────┐        │
│        ▼                     ▼                     ▼        │
│ ┌───────────────┐     ┌───────────────┐     ┌─────────────┐ │
│ │ Azure Service │     │ SQL           │     │ Azure       │ │
│ │ Bus adapter   │     │ persistence   │     │ Storage     │ │
│ │               │     │               │     │ persistence │ │
│ │ Send          │     │ Inbox         │     │ Blob payload│ │
│ │ Publish       │     │ Outbox        │     │ Claim check │ │
│ │ Schedule      │     │ Saga state    │     │ Audit blobs │ │
│ └───────────────┘     └───────────────┘     └─────────────┘ │
└─────────────────────────────────────────────────────────────┘
```

When SQL outbox is enabled, dispatch is a separate application-owned activity over `SqlMiniBusOutboxDispatcher`. Supported scheduling models include manual commands, optional hosted-service dispatch for worker-style hosts, dedicated worker processes, and timer-triggered Azure Functions dispatchers.

---

## 5. Project/package layout

Current solution structure. The implementation includes core messaging, Azure Service Bus transport, Azure Functions processing, source-generated Function wrappers, analyzers, SQL persistence, Azure Storage persistence, testing helpers, templates, and local reference samples. Some older conceptual package names, such as a standalone observability package, were folded into the runtime packages instead of becoming separate projects.

```text
MiniBus.sln

/src
  /MiniBus.Core
    Auditing
    ClaimCheck
    Contracts
    Context
    Handlers
    Headers
    Identity
    Persistence
    Recoverability
    Routing
    Sagas
    Serialization

  /MiniBus.AzureServiceBus
    Dispatching
    Recoverability
    Routing
    TransportMessageMapping

  /MiniBus.AzureFunctions
    DependencyInjection
    Processing
    Settlement

  /MiniBus.AzureFunctions.SourceGenerators

  /MiniBus.Analyzers

  /MiniBus.Persistence.Sql
    DependencyInjection
    Schema

  /MiniBus.Persistence.AzureStorage
    DependencyInjection

  /MiniBus.Tooling.Core

  /MiniBus.Tooling.Sql

  /MiniBus.Tooling.AzureServiceBus

  /MiniBus.Tooling.Cli

  /MiniBus.Tooling.Web

  /MiniBus.Testing

  /MiniBus.Templates

/samples
  /MiniBus.Samples.AppHost
  /MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp
  /MiniBus.Samples.Contracts
  /MiniBus.Samples.Billing.FunctionApp
  /MiniBus.Samples.Inventory.FunctionApp

/tests
  /MiniBus.AcceptanceTests
  /MiniBus.Analyzers.Tests
  /MiniBus.Core.Tests
  /MiniBus.AzureServiceBus.Tests
  /MiniBus.AzureServiceBus.IntegrationTests
  /MiniBus.AzureFunctions.Tests
  /MiniBus.AzureFunctions.SourceGenerators.Tests
  /MiniBus.Persistence.AzureStorage.Tests
  /MiniBus.Persistence.Sql.Tests
  /MiniBus.Tooling.Core.Tests
  /MiniBus.Tooling.Sql.Tests
  /MiniBus.Tooling.Cli.Tests
  /MiniBus.Tooling.AzureServiceBus.Tests
  /MiniBus.Tooling.Web.Tests
  /MiniBus.Templates.Tests
  /MiniBus.Testing.Tests

/openspec
  project.md
  /changes
```

---

## 6. Main concepts

### 6.1 Endpoint

An endpoint is a logical message processor.

In MiniBus, an endpoint usually maps to:

```text
One Azure Function App
One logical input queue
One set of handlers
One endpoint name
One persistence configuration
```

SQL outbox dispatch can live outside the endpoint Function App. For production-style clarity, a separate timer-triggered dispatcher Function App can own draining the endpoint's SQL outbox while the processing Function App owns Service Bus trigger handling.

Example:

```text
Endpoint: Billing
Input queue: billing-queue
Handles:
  - CreateInvoice
  - CancelInvoice
  - PaymentReceived
Publishes:
  - InvoiceCreated
  - InvoiceCancelled
```

### 6.2 Message

All MiniBus messages implement `IMessage`.

```csharp
public interface IMessage
{
}
```

### 6.3 Command

A command asks one logical endpoint to perform work.

```csharp
public interface ICommand : IMessage
{
}
```

Rules:

- A command should have exactly one logical owner.
- A command is sent to a queue.
- A command should usually be named imperatively.

Examples:

```csharp
public sealed record CreateInvoice(Guid InvoiceId, Guid CustomerId, decimal Amount) : ICommand;
public sealed record ReserveInventory(Guid OrderId, IReadOnlyCollection<OrderLine> Lines) : ICommand;
```

### 6.4 Event

An event announces that something already happened.

```csharp
public interface IEvent : IMessage
{
}
```

Rules:

- An event may have zero, one, or many subscribers.
- An event should be published to a topic.
- An event should usually be named in past tense.

Examples:

```csharp
public sealed record InvoiceCreated(Guid InvoiceId, Guid CustomerId) : IEvent;
public sealed record InventoryReserved(Guid OrderId) : IEvent;
```

### 6.5 Handler

A handler processes one message type.

```csharp
public interface IHandleMessages<in TMessage>
    where TMessage : IMessage
{
    Task Handle(TMessage message, MiniBusContext context, CancellationToken cancellationToken);
}
```

Handlers should:

- Contain application-specific business logic.
- Use injected dependencies through constructor injection.
- Use `MiniBusContext` for outgoing messages.
- Avoid direct Azure Service Bus SDK dependencies.
- Be easy to unit test.

---

## 7. MiniBusContext

`MiniBusContext` is the main API available inside handlers.

Initial API:

```csharp
public abstract class MiniBusContext
{
    public abstract string EndpointName { get; }

    public abstract string MessageId { get; }

    public abstract string CorrelationId { get; }

    public abstract string? CausationId { get; }

    public abstract IReadOnlyDictionary<string, string> Headers { get; }

    public abstract Task Send<TCommand>(
        TCommand command,
        CancellationToken cancellationToken = default)
        where TCommand : ICommand;

    public abstract Task Publish<TEvent>(
        TEvent @event,
        CancellationToken cancellationToken = default)
        where TEvent : IEvent;

    public abstract Task Schedule<TMessage>(
        TMessage message,
        DateTimeOffset dueTime,
        CancellationToken cancellationToken = default)
        where TMessage : IMessage;
}
```

Important design decision:

- `Send`, `Publish`, and `Schedule` do not necessarily send immediately.
- When outbox is enabled, outgoing operations are captured and persisted first.
- Dispatching happens only after successful business processing and SQL commit.
- When SQL outbox is not enabled, the Azure Functions adapter dispatches outgoing operations directly through the Azure Service Bus transport.
- When SQL outbox is enabled, applications choose the drain scheduler: manual command, hosted service, dedicated worker process, or timer-triggered Function.

---

## 8. Message headers

MiniBus should store metadata in Azure Service Bus application properties.

The following list includes design ideas. For the implemented names see [core headers](../src/MiniBus.Core/Headers/MiniBusHeaderNames.cs), [retry headers](../src/MiniBus.Core/Recoverability/MiniBusRecoverabilityHeaderNames.cs) and [claim-check headers](../src/MiniBus.Core/ClaimCheck/MiniBusClaimCheckHeaderNames.cs).

```text
MiniBus.MessageId
MiniBus.MessageType
MiniBus.EnclosedMessageTypes
MiniBus.EndpointName
MiniBus.CorrelationId
MiniBus.CausationId
MiniBus.ConversationId
MiniBus.ReplyTo
MiniBus.OriginatingEndpoint
MiniBus.OriginatingMachine
MiniBus.ContentType
MiniBus.SchemaVersion
MiniBus.Retry.ImmediateAttempt
MiniBus.Retry.DelayedAttempt
MiniBus.Retry.MaxImmediateAttempts
MiniBus.Retry.MaxDelayedAttempts
MiniBus.OriginalMessageId
MiniBus.Exception.Type
MiniBus.Exception.Message
MiniBus.Exception.StackTraceHash
MiniBus.CreatedUtc
```

Header responsibilities:

- `MessageId`: stable identity for idempotency.
- `CorrelationId`: groups related messages.
- `CausationId`: points to the message that caused the current outgoing message.
- `ConversationId`: groups an end-to-end business conversation.
- `MessageType`: resolves the concrete .NET contract type.
- `SchemaVersion`: supports contract evolution.

---

## 9. Serialization

Default serializer:

```text
System.Text.Json
```

Initial conventions:

- Use UTF-8 JSON.
- Use explicit message type headers.
- Prefer records for immutable message contracts.
- Avoid framework-specific types in message contracts.
- Keep message contracts small.
- Use Blob Storage claim-check for large payloads.

Serializer interface

```csharp
public interface IMessageSerializer
{
    BinaryData Serialize(object message, Type messageType);

    object Deserialize(BinaryData body, Type messageType);
}
```

---

## 10. Routing

Routing maps message types to Azure Service Bus entities.

### 10.1 Command routing

Commands are routed to queues.

Example configuration:

```csharp
var routes = new AzureServiceBusTransportRoutes();
routes.MapCommand<CreateInvoice>("billing-queue");
routes.MapCommand<ReserveInventory>("inventory-queue");
```

Rules:

- Every command must have one route.
- Missing command route should fail fast at startup or before send.
- Duplicate conflicting command routes should fail at startup.

### 10.2 Event routing

Events are published to topics.

Example:

```csharp
routes.MapEvent<InvoiceCreated>("domain-events");
services.AddSingleton(routes);
```

Initial recommendation:

```text
Use one shared topic called domain-events.
Use application properties and subscription filters for event type filtering.
```

Alternative future option:

```text
Use one topic per event type.
```

---

## 11. Azure Functions integration

MiniBus should provide a processor that can be called from an Azure Function trigger.

Example manual adapter:

```csharp
public sealed class BillingFunction
{
    private readonly MiniBusProcessor _processor;

    public BillingFunction(MiniBusProcessor processor)
    {
        _processor = processor;
    }

    [Function("BillingInput")]
    public Task Run(
        [ServiceBusTrigger("billing-queue", Connection = "ServiceBus", AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions actions,
        CancellationToken cancellationToken)
    {
        return _processor.ProcessAsync(
            message,
            actions,
            cancellationToken);
    }
}
```

Important constraint:

Azure Functions trigger bindings are static. MiniBus cannot fully hide trigger declarations at runtime.

Manual wrappers and [source-generated wrappers](../src/MiniBus.AzureFunctions.SourceGenerators/README.md) are both available. Follow [Microsoft's manual settlement guidance](https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-service-bus-trigger) when passing message actions. Generated wrappers, the starter template and the sample apps set `AutoCompleteMessages = false` on each Service Bus trigger.

---

## 12. Processing pipeline

[MiniBusProcessor](../src/MiniBus.AzureFunctions/Processing/MiniBusProcessor.cs) loads headers before the first attempt. Each attempt owns a fresh DI scope shared by handlers and registered sagas. The processor awaits disposal before retrying or returning, including on cancellation. Its internal pipeline runs in this order.

1. `PersistenceBehavior` opens the optional session. With inbox enabled, it reserves the logical message ID and skips the inner pipeline for duplicates.
2. `ReceivedMetadataValidationBehavior` validates retry counters and reads any claim-check reference. `MessageTypeResolutionBehavior`, `ClaimCheckPayloadResolutionBehavior` and `MessageDeserializationBehavior` resolve the contract and body.
3. `HandlerContextBehavior` creates the handler context. `HandlerInvocationBehavior` runs ordinary handlers before `SagaInvocationBehavior` runs matching sagas.
4. On return, `PersistenceBehavior` commits the session, including captured outgoing operations. A separate dispatcher can now drain committed rows.

The overload with message actions owns immediate retries, delayed retry scheduling, optional audit and settlement. Settlement errors propagate to the host without repeating the processing attempt. The overload without actions performs a single attempt and leaves settlement to the caller. Pipeline behaviors are internal. See the [review](../docs/architecture-review.md#findings) for known gaps.

---

## 13. Recoverability

Invalid envelopes and exceptions marked with `IMiniBusPermanentFailure` bypass retries. See [permanent failures and retry limits](../src/MiniBus.AzureFunctions/README.md#permanent-failures-and-retry-limits) for the shared immediate retry budget and redaction options.

### 13.1 Immediate retries

Immediate retries happen in memory within the same function invocation.

Example:

```text
ImmediateRetries = 3
```

Flow:

```text
Handler throws
  ↓
Start another processing attempt immediately
  ↓
If still failing, continue to delayed retry
```

### 13.2 Delayed retries

Delayed retries should use Azure Service Bus scheduled messages.

Example:

```text
DelayedRetries:
  10 seconds
  1 minute
  5 minutes
```

Flow:

```text
Handler fails after immediate retries
  ↓
Create copy of incoming message
  ↓
Increment MiniBus.Retry.DelayedAttempt
  ↓
Schedule message for later
  ↓
Complete original after the retry copy is accepted
```

Retry scheduling is separate from the SQL outbox. If scheduling or completion of the original in the delayed retry path fails, the exception propagates. A retry copy might already exist. Each attempt gets a deterministic transport ID while the inbox keeps the original logical ID. Event consumers must [map a retry queue](../src/MiniBus.AzureServiceBus/README.md#delayed-retry-queues) owned by that endpoint.

### 13.3 Dead-lettering

With dead-lettering enabled, [RecoverabilityDecisionMaker](../src/MiniBus.Core/Recoverability/RecoverabilityDecisionMaker.cs) uses `MiniBus retries exhausted` when retries run out. The description includes the exception type and message, retry counts and limits, and original message ID when available. Treat exception details as sensitive. With dead-lettering disabled, the exception propagates.

---

## 14. Inbox

SQL reserves the endpoint and logical ID by inserting the inbox record before invoking handlers. A duplicate key skips business work. A rollback of a MiniBus-owned transaction undoes the reservation. Retention determines how long the endpoint remembers a delivery.

Use the [shipped SQL scripts](../src/MiniBus.Persistence.Sql/Schema/) in filename order. A handler's own database connection and external side effects are outside the default session. Use [scoped handler commands](../src/MiniBus.Persistence.Sql/README.md#handler-sql-commands) to join the processing transaction.

---

## 15. Outbox

The optional SQL outbox stores one row per outgoing operation with a deterministic outgoing ID. Enable it for durable workflows and run a dispatcher. The [SQL package guide](../src/MiniBus.Persistence.Sql/README.md) covers configuration and cleanup.

Outbox processing:

```text
1. Handler calls context.Send, context.Publish or context.Schedule.
2. MiniBus records outgoing operation in memory.
3. MiniBus persists outgoing operations to MiniBus.Outbox inside the SQL transaction.
4. SQL transaction commits.
5. A dispatcher claims committed outbox rows later.
6. The dispatcher sends outgoing messages through the configured transport.
7. MiniBus marks outbox rows as dispatched.
```

Dispatcher scheduling choices:

```text
Manual command:
  Application resolves SqlMiniBusOutboxDispatcher and drains on demand.

Hosted service:
  AddMiniBusSqlHostedOutboxDispatch registers an opt-in BackgroundService.

Timer-triggered Function:
  MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp demonstrates a separate timer host.

Dedicated worker:
  Application hosts the same dispatcher in an independently scaled process.
```

Crash behavior:

```text
Crash before SQL commit:
  The SQL transaction rolls back. Independent external effects can remain.

Crash after SQL commit but before dispatch:
  Inbox/outbox records exist. Outbox dispatcher can send later.

Crash after dispatch but before mark dispatched:
  Outgoing message may be sent again. Use deterministic MessageId and receiver inbox.

Crash after mark dispatched but before incoming complete:
  Incoming message may retry. Inbox prevents duplicate business processing.
```

---

## 16. Saga support

Sagas are long-running workflows with persisted state.

Current MVP status:

- Core saga contracts, explicit correlation, saga invocation, and persistence abstractions exist.
- `InMemorySagaPersistence` is intended for tests and samples only.
- Production SQL saga persistence exists in `MiniBus.Persistence.Sql`, with optimistic concurrency and explicit schema scripts.

[MiniBusSaga<TData>](../src/MiniBus.Core/Sagas/MiniBusSaga.cs) attaches state implementing [ISagaData](../src/MiniBus.Core/Sagas/ISagaData.cs). The [SQL schema](../src/MiniBus.Persistence.Sql/Schema/003-sagas.sql) keys state by data type and correlation ID, retains completion metadata and uses a rowversion for optimistic concurrency.

Concurrency model:

```text
Use optimistic concurrency.
If concurrent updates happen, one wins and the other fails.
Failed concurrent update should go through recoverability.
```

[Service Bus sessions](../docs/scaling-on-azure.md#service-bus-sessions) support exclusive processing per business key within a queue or subscription. Retry and parallel dispatch can reorder arrivals.

---

## 17. Scheduled messages and timeouts

MiniBus should support delayed delivery through Azure Service Bus scheduled messages.

API:

```csharp
await context.Schedule(
    new CancelOrderIfPaymentMissing(orderId),
    DateTimeOffset.UtcNow.AddMinutes(15),
    cancellationToken);
```

Use cases:

- Saga timeouts.
- Delayed retries.
- Follow-up work.
- Reminder messages.

Initial implementation:

```text
Use ServiceBusSender.ScheduleMessageAsync.
```

Future implementation:

```text
Optional SQL timeout table with dispatcher.
```

---

## 18. Large payloads / Claim Check

Service Bus messages should stay small.

MiniBus should support optional claim-check behavior:

```text
If serialized body exceeds configured threshold:
  1. Store payload in Azure Blob Storage.
  2. Replace message body with compact claim-check envelope metadata.
  3. Add MiniBus.ClaimCheck.* headers.
  4. Receiver downloads payload before deserialization.
```

Configuration example:

```csharp
services.AddMiniBusAzureStoragePersistence(
    connectionString,
    containerName: "minibus-payloads",
    options =>
    {
        options.BlobNamePrefix = "payloads";
        options.PayloadRetention = TimeSpan.FromDays(7);
    })
    .AddMiniBusAzureBlobClaimCheck(payloadThresholdBytes: 128 * 1024);
```

---

## 19. Observability

MiniBus should provide first-class diagnostics.

Minimum observability:

- Structured logs.
- Correlation ID in every log entry.
- Message type.
- Endpoint name.
- Handler type.
- Retry attempt.
- Processing duration.
- Outcome: completed, retried, dead-lettered, skipped as duplicate.
- Outbox dispatch duration.
- Saga correlation ID when available.

Recommended trace model:

```text
Activity: MiniBus.Process
  Tags:
    messaging.system = azure_service_bus
    messaging.destination.name = queue/topic
    minibus.endpoint = Billing
    minibus.message_type = CreateInvoice
    minibus.message_id = ...
    minibus.correlation_id = ...
```

---

## 20. Configuration model

Current MVP registration shape:

```csharp
services.AddMiniBusAzureFunctions(options =>
{
    options.EndpointName = "Billing";
    options.EnableSagas = true;
    options.Recoverability.ImmediateRetries = 3;
    options.Recoverability.DelayedRetries.Add(TimeSpan.FromSeconds(10));
    options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1));
    options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(5));
    options.Recoverability.DeadLetterAfterRetriesExhausted = true;
});
```

Future unified configuration shape, after SQL persistence and transport registration are centralized:

```csharp
services.AddMiniBus(options =>
{
    options.EndpointName = "Billing";

    options.UseSystemTextJson();

    options.UseAzureServiceBus(serviceBus =>
    {
        serviceBus.ConnectionName = "ServiceBus";
        serviceBus.InputQueue = "billing-queue";
        serviceBus.EventsTopic = "domain-events";
    });

    options.UseSqlPersistence(sql =>
    {
        sql.ConnectionStringName = "MiniBusSql";
        sql.EnableInbox = true;
        sql.EnableOutbox = true;
        sql.EnableSagas = true;
    });

    options.Routing.MapCommand<CreateInvoice>("billing-queue");
    options.Routing.MapCommand<ReserveInventory>("inventory-queue");

    options.Routing.PublishToTopic<InvoiceCreated>("domain-events");

    options.Recoverability.ImmediateRetries = 3;
    options.Recoverability.DelayedRetries =
    [
        TimeSpan.FromSeconds(10),
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5)
    ];
    options.Recoverability.DeadLetterAfterRetriesExhausted = true;
});
```

---

## 21. Coding conventions

### 21.1 General

- Use C# 10.
- Prefer nullable reference types.
- Prefer small focused classes.
- Use constructor injection.
- Avoid service locator usage.
- Avoid static mutable state.
- Prefer explicit configuration over hidden conventions.
- Use internal types where public API is not required.
- Public API should be stable and minimal.

### 21.2 Async

- All I/O must be async.
- Public async methods must accept `CancellationToken` unless there is a strong reason not to.
- Avoid sync-over-async.
- Avoid `Task.Result` and `.Wait()`.

### 21.3 Exceptions

- Framework exceptions should be specific.
- Do not swallow exceptions silently.
- Recoverability behavior decides whether to retry, schedule, or dead-letter.
- Handler exceptions should preserve original exception information.

### 21.4 Serialization

- Message contracts should avoid behavior.
- Message contracts should not depend on EF Core entities.
- Message contracts should not expose Azure SDK types.
- Use records for immutable messages where practical.

### 21.5 Testing

- Core pipeline behavior should be unit tested.
- Azure Service Bus integration should have integration tests.
- SQL persistence should have integration tests.
- Handlers should be testable with `MiniBus.Testing`.

---

## 22. Testing strategy

### 22.1 Unit tests

Test:

- Routing lookup.
- Header propagation.
- Serialization and deserialization.
- Handler discovery.
- Pipeline ordering.
- Retry policy decisions.
- Inbox duplicate detection logic.
- Outbox operation capture.
- Saga mapping.

### 22.2 Integration tests

Test with:

- Azure Service Bus emulator or real test namespace.
- SQL Server container or LocalDB.
- Azurite for Blob/Table storage where possible.

Integration test scenarios:

```text
Send command to queue and invoke handler.
Publish event to topic and receive through subscription.
Handler throws and immediate retry is attempted.
Handler throws and delayed retry is scheduled.
Retries exhausted and message is dead-lettered.
Outbox persists outgoing message before dispatch.
Duplicate incoming message is skipped.
Saga state is created and updated.
Saga concurrency conflict is retried.
Large payload is stored in Blob Storage.
```

### 22.3 Handler testing API

Direct handler test with [MiniBus.Testing](../src/MiniBus.Testing/README.md)

```csharp
var context = new TestableMiniBusContext();

var handler = new CreateInvoiceHandler(dbContext);

await handler.Handle(
    new CreateInvoice(invoiceId, customerId, 100m),
    context,
    CancellationToken.None);

var published = context.SinglePublished<InvoiceCreated>();
```

---

## 23. MVP implementation plan

The phases below record the original design. See [the backlog](backlog.md#remaining-feature-backlog) for current status and [the README](../README.md) for supported setup.

### Phase 1 — Core abstractions

Implement:

- `IMessage`
- `ICommand`
- `IEvent`
- `IHandleMessages<TMessage>`
- `MiniBusContext`
- `IMessageSerializer`
- `SystemTextJsonMessageSerializer`
- Foundational options needed by processors and transports
- Routing registry
- Handler registry
- Basic handler invocation

Out of scope:

- Outbox
- Sagas
- Delayed retries
- Source generator

### Phase 2 — Azure Service Bus transport

Implement:

- Service Bus message creation.
- Header mapping to application properties.
- Queue send.
- Topic publish.
- Scheduled send.
- Message type resolution.

Out of scope:

- Advanced retry.
- Sessions.
- Batch sending.

### Phase 3 — Azure Functions adapter

Implement:

- `MiniBusProcessor`.
- Adapter from `ServiceBusReceivedMessage`.
- Adapter from `ServiceBusMessageActions`.
- Manual trigger wrapper pattern.
- Basic settlement behavior that later composes with recoverability.

Out of scope:

- Source-generated functions.

### Phase 4 — Recoverability

Implement:

- Immediate retry behavior.
- Delayed retry behavior.
- Dead-letter behavior.
- Retry headers.
- Exception metadata.

### Phase 5 — Saga abstractions

Implement:

- Saga base type.
- Saga data contract.
- Saga correlation mapping.
- Saga persistence abstraction.
- Optimistic-concurrency-ready persistence metadata.
- In-memory persistence for tests and samples.

Out of scope:

- Saga timeout-specific APIs.
- Service Bus sessions.

### Phase 6 — Processing pipeline refactor

Implement:

- Pipeline context.
- Transport receive behavior.
- Deserialization and header behaviors.
- Correlation behavior.
- Recoverability behavior.
- Saga behavior.
- Handler invocation behavior.
- Outgoing dispatch behavior.
- Settlement behavior.

Section 12 describes the implemented pipeline and the responsibilities retained by `MiniBusProcessor`.

### Phase 7 — SQL persistence and production reliability

Implemented baseline:

- SQL connection abstraction.
- First-class SQL Server/Azure SQL provider support with `Microsoft.Data.SqlClient`, connection-string registration, and SQL Server-backed integration tests.
- Transaction boundary shared by MiniBus persistence and business data where configured.
- Inbox table.
- Outbox table.
- Outbox dispatch.
- Deterministic outgoing message IDs for outbox replay.
- SQL saga persistence.
- Explicit SQL schema scripts.
- Cleanup policy.
- Optional hosted-service outbox dispatch.
- Timer-triggered Azure Functions SQL outbox dispatcher reference path.

### Phase 8 — Azure Storage support

Implemented baseline:

- Blob payload store.
- Receive-side claim-check resolution.
- Audit blob writer.

Deferred:

- Optional Table Storage inbox.
- Optional Table Storage saga store.

### Phase 9 — Observability

Implemented inside the current runtime packages:

- Structured logging integration.
- OpenTelemetry-friendly activities.
- Correlation-aware log scopes.
- Metrics for processing, retries, dead-lettering, outbox dispatch, and saga handling.

### Phase 10 — Developer experience

Implemented baseline:

- Source generator for function wrappers.
- Roslyn analyzers.
- Templates.
- Sample apps.
- Documentation.
- Testing helpers.

### Phase 11 — Operational tooling

Implemented baseline:

- Provider-neutral tooling core for read models, filters, timeline fragments, reader interfaces, and explicit action contracts.
- SQL tooling readers for inbox, outbox, and saga state.
- Best-effort SQL message/correlation timeline assembly.
- Bounded SQL outbox drain action wrapper over `SqlMiniBusOutboxDispatcher`.
- First CLI command surface for local SQL troubleshooting with table and JSON output.
- Packaged `MiniBus.Tooling.Web` surface with a read-only ASP.NET Core Minimal API and React/TypeScript UI for local list, detail, and timeline inspection.
- Aspire AppHost for local sample orchestration across SQL Server, Azurite, the Azure Service Bus emulator, Billing, Inventory, the Billing outbox dispatcher, and `MiniBus.Tooling.Web` with shared emulator, SQL, and Functions settings.
- Documentation for local SQL configuration, read-only inspection, explicit actions, redaction defaults, and deferred tooling surfaces.

Planned direction:

- Build CLI and UI as two front doors over the same tooling core, not as separate implementations.
- Use CLI commands for repeatable local troubleshooting, scripted operations, CI diagnostics, and safe administrative actions.
- Use a local UI for correlated operational understanding: message timelines, inbox/outbox state, saga state, dispatch outcomes, logs, traces, metrics, and broker state.
- Keep tooling focused on observing and operating MiniBus runtime state; it must not become a second message-processing runtime.
- Prefer provider modules for SQL persistence, Azure Service Bus, and observability backends.
- Evolve `MiniBus.Tooling.Web` with additional read-only providers before adding mutating browser actions.
- Keep Aspire as the preferred local sample orchestration entry point when running SQL Server, Service Bus emulator, Function Apps, dispatcher hosts, and `MiniBus.Tooling.Web` together.
- Keep Aspire as a development/sample orchestration concern rather than a runtime dependency of MiniBus packages.

Conceptual shape:

```text
                  ┌────────────────────────┐
                  │  MiniBus.Tooling.Core  │
                  │  readers + actions     │
                  └───────────┬────────────┘
                              │
          ┌───────────────────┼───────────────────┐
          │                   │                   │
          ▼                   ▼                   ▼
 ┌────────────────┐   ┌────────────────┐   ┌────────────────┐
 │ CLI console    │   │ Tooling Web    │   │ provider       │
 │ scripts/CI/dev │   │ Minimal API    │   │ modules        │
 └────────────────┘   │ + React TS UI  │   └────────────────┘
                      └────────────────┘
```

Initial operational surfaces:

- SQL inbox records: endpoint, logical message id, timestamps, correlation metadata, and duplicate-processing evidence.
- SQL outbox records: pending/claimed/dispatched/failed state, operation kind, due time, attempt metadata, last error, and deterministic outgoing message id.
- SQL saga records: saga type, correlation id, completion state, updated timestamp, version metadata, and serialized state inspection with appropriate redaction boundaries.
- Azure Service Bus entities: configured queues, topics, subscriptions, active/dead-letter counts, and dead-letter peek where credentials allow it.
- Observability: structured MiniBus logs, traces, metrics, and audit records when the application has configured a readable sink.
- The CLI supports broker inventory and read-only DLQ peek. SQL drain requires an application-configured dispatcher. DLQ resubmission remains deferred.

The main value of the UI is correlation rather than replacing Azure Portal or Service Bus Explorer:

```text
Message 123
  ├─ inbox: processed by Billing endpoint
  ├─ saga: BillingSaga/order-42 updated
  ├─ outbox: InvoiceCreated published
  ├─ broker: message visible in inventory subscription
  └─ logs/traces: handler completed with correlated diagnostics
```

Custom application logs should not be scraped from arbitrary console output. Tooling should read structured logs only through an explicit sink such as local JSON files, OpenTelemetry collector output, Application Insights/Azure Monitor, or a future MiniBus-native audit/event store.

---

## 24. Non-goals

MiniBus should not initially support:

- Multiple transports.
- RabbitMQ.
- Kafka.
- MSMQ.
- Distributed transactions.
- Full compatibility with any existing message bus framework.
- Full saga DSL parity with any existing message bus framework.
- Enterprise-scale graphical service control tooling that attempts to replace Azure Portal, Service Bus Explorer, or a full observability platform.
- Automatic Azure infrastructure provisioning.
- Multi-tenant framework complexity.
- Complex plugin ecosystem.

These can be revisited later only if there is a clear use case.

---

## 25. Important design decisions

### 25.1 Use SQL as the primary reliability store

SQL is the preferred persistence option for:

- Inbox
- Outbox
- Sagas
- Transactional consistency with business data

Azure Storage is useful but should not be the primary consistency mechanism when business data is also in SQL.

### 25.2 Keep Azure Functions as adapter only

The framework should not put business logic in function classes.

Function classes should only call `MiniBusProcessor`.

### 25.3 Prefer explicit routes

Do not rely too much on naming conventions.

Explicit routing makes Copilot-generated code safer and makes production behavior more predictable.

### 25.4 Outbox should be opt-in for MVP, but strongly recommended

During early MVP, simple send/publish can work without outbox.

For production business workflows, outbox should be enabled.

### 25.5 Support manual wrappers before source generation

Source generation improves developer experience, but manual trigger wrappers are easier to debug and should come first.

---

## 26. Example end-to-end flow

This sketch shows handler intent. A separate `SaveChangesAsync` does not enlist the business context in MiniBus SQL persistence. See the [Functions adapter guide](../src/MiniBus.AzureFunctions/README.md) for registration and service lifetimes.

Example command:

```csharp
public sealed record CreateInvoice(
    Guid InvoiceId,
    Guid CustomerId,
    decimal Amount) : ICommand;
```

Handler:

```csharp
public sealed class CreateInvoiceHandler : IHandleMessages<CreateInvoice>
{
    private readonly BillingDbContext _dbContext;

    public CreateInvoiceHandler(BillingDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task Handle(
        CreateInvoice message,
        MiniBusContext context,
        CancellationToken cancellationToken)
    {
        var invoice = new Invoice
        {
            Id = message.InvoiceId,
            CustomerId = message.CustomerId,
            Amount = message.Amount
        };

        _dbContext.Invoices.Add(invoice);

        await _dbContext.SaveChangesAsync(cancellationToken);

        await context.Publish(
            new InvoiceCreated(message.InvoiceId, message.CustomerId),
            cancellationToken);
    }
}
```

Function wrapper:

```csharp
public sealed class BillingInputFunction
{
    private readonly MiniBusProcessor _processor;

    public BillingInputFunction(MiniBusProcessor processor)
    {
        _processor = processor;
    }

    [Function("BillingInput")]
    public Task Run(
        [ServiceBusTrigger("billing-queue", Connection = "ServiceBus", AutoCompleteMessages = false)]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions actions,
        CancellationToken cancellationToken)
    {
        return _processor.ProcessAsync(
            message,
            actions,
            cancellationToken);
    }
}
```

---

## 27. Current planning questions

Resolved early questions:

1. MiniBus is `net10.0`-first for runtime packages, with analyzers/source generators targeting `netstandard2.0`.
2. SQL persistence uses raw ADO.NET and `Microsoft.Data.SqlClient`, not Dapper or EF Core.
3. SQL schema is shipped as explicit scripts rather than framework-owned runtime migrations.
4. Source generation is part of the developer-experience baseline, while manual wrappers remain supported.
5. SQL outbox dispatch is separate from message processing; supported scheduling models include manual drains, hosted-service drains, dedicated workers, and timer-triggered Functions.
6. MiniBus operational tooling should start from a shared tooling core, with CLI and UI as clients over the same read/action model.
7. Aspire is a good fit for local sample orchestration, but it should not become a runtime dependency of MiniBus packages.

Open or deferred questions:

1. Should runtime packages eventually multi-target older supported LTS frameworks?
2. Should MiniBus support broker-managed session state in addition to session identity and locking?
3. Should event topology remain a shared topic with subscriptions, or should a one-topic-per-event-type topology be added?
4. Should message schema versioning become a first-class MiniBus concern?
5. Should optional Azure Table Storage inbox/saga persistence become a SQL-free reliability mode?
6. Which structured log source should the first local tooling implementation read?
7. Should MiniBus eventually own a durable audit/event store for message timelines, or rely on configured logging/tracing backends?

---

## 28. Active OpenSpec changes

Run `openspec list` for current changes, including completed work awaiting archival. Use `openspec status --change <name>` to inspect a change and check its `tasks.md` for implementation progress.

---

## 29. Copilot guidance

When using GitHub Copilot, prefer small implementation prompts.

Good prompt pattern:

```text
Implement the next task from openspec/changes/add-core-message-processing/tasks.md.
Follow the architecture in openspec/project.md.
Only modify MiniBus.Core and MiniBus.Core.Tests.
Keep public APIs minimal.
Add unit tests for the new behavior.
```

Avoid broad prompts like:

```text
Build MiniBus.
Implement a clone of an existing message bus framework.
Create the whole framework.
```

Copilot should be used change-by-change, not as a one-shot framework generator.
