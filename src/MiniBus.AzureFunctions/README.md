# MiniBus.AzureFunctions

See [Scaling MiniBus on Azure](https://github.com/kipurane/MiniBus/blob/main/docs/scaling-on-azure.md#choose-concurrency) for Service Bus trigger settings, hosting plans and shared state.

Configure stable wire identities through `options.MessageIdentities` in `AddMiniBusAzureFunctions`. The processor and dependency-injected transport and SQL services share that registry. See the root README for aliases and deployment order.

`MiniBus.AzureFunctions` provides Azure Functions isolated worker integration for processing Azure Service Bus trigger messages through MiniBus.

Manual Azure Functions wrappers remain a supported integration model. They keep static trigger declarations in the function app and delegate processing to `MiniBusProcessor`. Applications can also opt into source-generated wrappers through `MiniBus.AzureFunctions.SourceGenerators` when they want MiniBus to generate the repetitive wrapper class.

```csharp
using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using MiniBus.AzureFunctions.Processing;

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
        return _processor.ProcessAsync(message, actions, cancellationToken);
    }
}
```

Handlers still implement `IHandleMessages<TMessage>` from `MiniBus.Core` and receive only the deserialized message, `MiniBusContext`, and `CancellationToken`.

The overload with message actions applies the configured retry policy and settles the message. The overload without actions executes one attempt and propagates failures. With actions, [Microsoft recommends disabling automatic completion](https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-service-bus-trigger) so the host does not attempt another completion.

## Generated wrappers

Generated queue and topic subscription wrappers, the starter template and sample apps set `AutoCompleteMessages = false` on each trigger. Rebuild apps that use the generator and check existing manual wrappers, including those created with earlier templates.

`MiniBus.AzureFunctions.SourceGenerators` can generate the same thin wrapper shape from assembly-level declarations in the Function App project. The declaration attributes live in the reserved `MiniBus.AzureFunctions.SourceGenerators.Declarations` namespace and require explicit trigger metadata; there are no optional generated type-name overrides in this version.

```csharp
using MiniBus.AzureFunctions.SourceGenerators.Declarations;

[assembly: MiniBusSourceGeneratedServiceBusQueueFunction(
    functionName: "BillingInput",
    queueName: "billing-queue",
    connection: "ServiceBus")]

[assembly: MiniBusSourceGeneratedServiceBusTopicFunction(
    functionName: "BillingEvents",
    topicName: "domain-events",
    subscriptionName: "billing",
    connection: "ServiceBus")]
```

The generated class is added to the consuming Function App assembly, injects `MiniBusProcessor`, and calls `ProcessAsync(ServiceBusReceivedMessage, ServiceBusMessageActions, CancellationToken)`. Manual wrappers and generated wrappers can coexist in the same app. The generator reports diagnostics for empty required values and duplicate generated function names.

Generated wrapper types are emitted into the reserved `MiniBus.AzureFunctions.__Generated` namespace. Application code should not define its own types in either reserved source-generator namespace.

## Registration

Register the Azure Functions adapter with endpoint and recoverability options:

```csharp
services.AddMiniBusAzureFunctions(options =>
{
    options.EndpointName = "Billing";
    options.Recoverability.ImmediateRetries = 3;
    options.Recoverability.DelayedRetries.Add(TimeSpan.FromSeconds(10));
    options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1));
    options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(5));
    options.Recoverability.DeadLetterAfterRetriesExhausted = true;
});
```

Immediate retries run inside the same `MiniBusProcessor` invocation. Delayed retries use Azure Service Bus scheduled message copies and preserve MiniBus correlation, original message id, retry, and exception headers.

Each `Send`, `Publish` or `Schedule` through the handler context creates a new message. It keeps the correlation ID and non-sensitive custom application headers and uses the received message ID as causation. Direct dispatch assigns a fresh ID. SQL outbox replay uses the same deterministic ID for every dispatch of a given operation.

The adapter excludes the incoming message and original IDs, type and content metadata, and the reserved `MiniBus.Retry.*`, `MiniBus.Exception.*` and `MiniBus.ClaimCheck.*` headers from new operations. The transport prepares the outgoing type and body independently. This applies to newly created operations. Existing queued messages and stored outbox rows retain their recorded headers.

**Upgrading event consumers.** Configure `routes.MapDelayedRetry<InvoiceCreated>("billing-queue")` on Billing and use a separate queue for each other consuming endpoint. Deploy the queue trigger before enabling delayed event retries. A missing event retry route causes scheduling to fail and leaves the original unsettled. A publish route or ordinary scheduled route alone is insufficient.

The retry's broker ID and `MiniBus.MessageId` change with each delayed attempt. Repeating the same schedule on the same queue reuses that attempt's ID. The inbox and recovery diagnostics use the first nonblank value among `MiniBus.OriginalMessageId`, `MiniBus.MessageId` and the broker ID. The scheduler stores that key in `MiniBus.OriginalMessageId` for later attempts.

### Validate endpoint configuration at startup

Call `AddMiniBusEndpointValidation` once alongside `AddMiniBusAzureFunctions`. Declare the contracts this endpoint receives, including saga-only messages. Keep outgoing-only contracts out of the list. The [Billing host](../../samples/MiniBus.Samples.Billing.FunctionApp/Program.cs) uses this pattern.

```csharp
services.AddMiniBusEndpointValidation(endpoint =>
{
    endpoint.IncludeTriggersFrom<BillingInputFunction>();
    endpoint.IncludeTriggersFrom<BillingEventsFunction>();
    endpoint.Queue<CreateInvoice>("billing-queue", "billing.create-invoice");
    endpoint.Subscription<InvoiceCreated>("domain-events", "billing", "billing.invoice-created");
    endpoint.RetryQueue<InvoiceCreated>("billing-queue");
});
```

The generic host checks the final registrations before hosted services start. Building a service provider alone does not run validation. The check constructs the processor and resolves scoped handlers without invoking them. Keep constructors free of business effects. Commands need a handler or an enabled, mapped saga. Call `endpoint.AllowUnhandledEvent<TEvent>()` for a declared event that may have no consumer. Existing consumers still run.

- Supply the expected primary identity to catch missing or renamed mappings. Omitting it allows the CLR fallback. Both paths check that the identity resolves back to the contract.
- Include all relevant function classes to compare declarations with literal Service Bus trigger attributes. The check does not expand settings expressions or query the broker. Omit the class list for declarations alone.
- With a transport route table, declare matching command queues, scheduled destinations and event topics. Receive-only endpoints without delayed retries can omit the table. Delayed retries must target a declared local queue for the contract. Declare a separate retry destination with `RetryQueue<TMessage>`.
- Durable outbox processing needs one owner. SQL hosted dispatch registers one automatically. For a timer or manual drain, set `endpoint.ExternalOutboxOwner` to its name instead. The check cannot establish whether an external process is running. Direct delivery needs no owner.
- SQL session factories open a connection and issue zero-row reads against the configured inbox and enabled outbox and saga tables. Apply all SQL scripts in filename order before startup. The check verifies required columns through script 006. It does not inspect indexes, apply migrations or verify data. Custom session factories can implement `IMiniBusSchemaValidator`.

### Permanent failures and retry limits

A committed inbox duplicate skips processing even if its contract has since been retired. For new deliveries, MiniBus checks the message type, retry counters and claim-check metadata before reading a payload or invoking handlers. If opening the inbox fails, MiniBus still checks the envelope before deciding whether to retry. An unknown or missing type, invalid claim-check flag or malformed enabled reference, or invalid attempt or limit header ends processing immediately. Omitted counters start at zero. Supply decimal digits in the range 0 through 2147483647. The local policy sets the limits.

With message actions and dead-lettering enabled, these failures go straight to the dead-letter queue with reason `MiniBus permanent failure`. The processor writes a minimal audit first, with identifiers, outcome, counters and failure type. If the rejected message has no ID, the audit ID stands in. Missing correlation falls back to the message ID. A failed audit still prevents settlement. With dead-lettering disabled or without actions, the original exception propagates.

A new command with no handler and no enabled saga mapping also fails permanently before inbox commit, even without startup validation. Unhandled events still complete. Committed duplicates still skip handler and saga lookup.

For normal deliveries, retries and duplicates, the processor uses the first nonblank correlation value from the MiniBus header or broker property. If both are missing it uses the logical message ID, including the original ID on a retry. The handler, inbox and audit share this value.

Application exceptions can implement `IMiniBusPermanentFailure` from `MiniBus.Core.Recoverability` to skip both retry tiers. Reserve it for failures that cannot improve on retry. A missing payload behind a valid reference, a transient SQL connection error or a handler timeout can still retry.

To limit extra calls during an outage, configure a shared budget when registering the endpoint.

```csharp
using MiniBus.Core.Recoverability;

services.AddMiniBusAzureFunctions(options =>
{
    options.Recoverability.ImmediateRetries = 2;
    options.Recoverability.ImmediateRetryBudget = new ImmediateRetryBudget(20, TimeSpan.FromMinutes(1));
    options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(2));
});
```

This example allows two immediate retries per delivery and at most 20 immediate retry decisions per fixed one-minute window across deliveries sharing the budget. The first decision starts the window. Once depleted, the processor uses the next configured delay or applies the exhausted policy. Without a budget only the per-message limits apply. Each host instance has its own budget. Limit host concurrency separately for first attempts, delayed deliveries and broker redelivery.

### Sensitive data

New operations, inbox header snapshots and audit headers exclude `Authorization`, `Proxy-Authorization`, `Cookie`, `Set-Cookie`, `X-Api-Key`, `Api-Key` and `X-Functions-Key` by default. Names are case-insensitive. Configure additional application headers and diagnostic capture during registration.

```csharp
services.AddMiniBusAzureFunctions(options =>
{
    options.SensitiveHeaders.Add("Session-Token");
    options.Recoverability.RedactExceptionMessages = true;
    options.Audit.CaptureInlineBodies = false;
    options.Audit.CaptureClaimCheckedBodies = false;
});
```

Redaction replaces exception messages in retry headers, dead-letter descriptions and stored header snapshots with `[REDACTED]`. Processor logs and trace tags omit exception text. The original exception still reaches callers on propagation. By default exception text and inline audit bodies are retained and claim-checked bodies are omitted. SQL dispatchers have a separate `RedactOutboxErrors` option.

Handlers and retries of the same work retain application headers. Protect the original broker message, including dead-lettered messages, and retry queues accordingly. Keep secrets out of identifiers, claim-check references and bodies. Configure application and host logging separately. Existing stored records are unchanged.

### Settlement failures

MiniBus applies recoverability to processing errors. After a successful attempt, a duplicate skip or a recovery decision, MiniBus writes any configured audit record before attempting settlement. An audit failure prevents settlement. A completion or dead-letter error propagates to the host without another handler invocation, retry copy or settlement attempt in that invocation.

The audit record describes the decision made before settlement. A timeout can leave the broker outcome unknown. A delayed copy may already exist, and the original message may be redelivered. Use an inbox and keep downstream effects idempotent.

The adapter is normally paired with Azure Service Bus transport registrations:

```csharp
services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>();
services.AddTransient<IHandleMessages<CreateInvoice>, CreateInvoiceHandler>();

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

`AddMiniBusAzureFunctions` registers the delayed retry scheduler. Register every ordinary handler explicitly. Use transient or scoped handlers and sagas when they depend on scoped services.

The singleton processor creates a fresh DI scope for each processing attempt, including each immediate retry. Handlers and registered sagas in the same attempt share scoped dependencies. The processor awaits async disposal before retrying or returning, including on failure or cancellation. The scope is separate from the Functions invocation scope. Singletons such as the default invokers still need to be safe for concurrent use. If you construct `MiniBusProcessor` directly, supply a provider that supports `IServiceScopeFactory`.

The processor reports the attempt outcome after scope disposal. A disposal failure stops an immediate retry and propagates to the host. A completed settlement stays completed even if cleanup fails. If another error or caller cancellation is already propagating, the processor preserves it and logs the cleanup error separately as `ScopeDisposalFailed`.

Use `MiniBus.Persistence.Sql` when the endpoint needs SQL inbox/outbox/saga persistence, and `MiniBus.Persistence.AzureStorage` when it needs Blob-backed claim-check or audit behavior. When a host dispatches SQL outbox rows, also register the transport as `IMiniBusOutboxDispatcher` from `MiniBus.Core.Persistence`.

```csharp
services.AddSingleton<IMiniBusOutboxDispatcher>(provider =>
    provider.GetRequiredService<AzureServiceBusTransportDispatcher>());
```

For a runnable local Functions reference path, the Billing sample under `samples/MiniBus.Samples.Billing.FunctionApp` and sibling Inventory endpoint under `samples/MiniBus.Samples.Inventory.FunctionApp` include manual queue and topic/subscription wrappers, a repo-owned Azure Service Bus emulator topology, a command seed mode, and emulator-gated acceptance verification. The wrappers stay thin: Service Bus trigger arguments still flow directly into `MiniBusProcessor.ProcessAsync`.

## Structured processing logs

MiniBus emits framework-level processing diagnostics through `Microsoft.Extensions.Logging`. Applications keep control of logging providers and sinks; MiniBus uses the host application's existing logging configuration and does not require a MiniBus-specific provider.

Each processing attempt creates a structured log scope after received headers are mapped. MiniBus log entries use stable property names such as `EndpointName`, `MessageType`, `MessageId`, `CorrelationId`, `CausationId`, `RetryAttempt`, `DelayedRetryAttempt`, `HandlerType`, `SagaType`, `SagaCorrelationId`, `ProcessingOutcome`, `OutboxOperationCount`, and `DeadLetterReason` when those values are available.

Processing logs include attempt start, completion, duplicate inbox skips, immediate retry, delayed retry scheduling, dead-lettering, propagated failure, handler invocation, saga invocation/completion, and outbox commit diagnostics. These logs are provider-neutral and are intended to be usable today while leaving OpenTelemetry tracing and metrics as separate observability features.

## OpenTelemetry processing traces

MiniBus emits provider-neutral processing traces through `System.Diagnostics.ActivitySource`. Applications can export these activities by configuring OpenTelemetry or another `ActivityListener`-based pipeline in the host app; MiniBus does not reference the OpenTelemetry SDK, choose exporters, configure resources, or require tracing to be enabled.

The stable ActivitySource name is `MiniBus.Processing` and the root processing activity name is `MiniBus.Process`. Treat both names as observability contracts when configuring `AddSource("MiniBus.Processing")` or log/trace filters.

Processing activities use Azure messaging and MiniBus-specific tags when values are available:

- `messaging.system`
- `minibus.endpoint`
- `minibus.message_type`
- `minibus.message_id`
- `minibus.correlation_id`
- `minibus.causation_id`
- `minibus.retry_attempt`
- `minibus.delayed_retry_attempt`
- `minibus.handler_type`
- `minibus.saga_type`
- `minibus.saga_correlation_id`
- `minibus.processing_outcome`
- `minibus.outbox_operation_count`
- `minibus.dead_letter_reason`

MiniBus records processing outcomes for completed messages, immediate retries, delayed retry scheduling, dead-lettering, duplicate inbox skips, propagated failures, saga completion, and outbox commits where the current pipeline has that context. Error status and exception tags are set for failed processing paths. When no listener is attached, tracing remains a no-op.

## Processing metrics

MiniBus emits provider-neutral metrics through `System.Diagnostics.Metrics`. Applications can export these instruments by configuring OpenTelemetry or another `MeterListener`-based pipeline in the host app; MiniBus does not reference the OpenTelemetry SDK, choose exporters, configure collectors, create dashboards, or require metrics to be enabled.

The stable processing Meter name is `MiniBus.Processing`. SQL outbox dispatch metrics use the stable Meter name `MiniBus.Persistence.Sql`. Treat Meter names, instrument names, units, and tag names as observability contracts when configuring `AddMeter(...)`, dashboards, or alerts.

Processing instruments:

- `minibus.processing.attempts` with unit `{attempt}`
- `minibus.processing.operations` with unit `{operation}`
- `minibus.processing.settlement_failures` with unit `{failure}`, tagged only by configured `minibus.endpoint` and `minibus.operation` (complete or dead-letter)
- `minibus.processing.duration` with unit `s`
- `minibus.processing.retries` with unit `{retry}`
- `minibus.processing.dead_letters` with unit `{message}`
- `minibus.processing.duplicates` with unit `{message}`
- `minibus.processing.failures` with unit `{failure}`
- `minibus.handler.duration` with unit `s`
- `minibus.saga.duration` with unit `s`
- `minibus.saga.completions` with unit `{saga}`

The operations counter uses `minibus.operation` (`audit`, `complete` or `dead-letter`) and `minibus.operation_outcome` (`completed` or `failed`). Disabled audit and caller-owned settlement produce no corresponding measurements. A scheduled retry increments the retry count when scheduling succeeds, even if completing the original later fails.

Terminal logs include `AuditOutcome`, `SettlementOperation` and `SettlementOutcome` when available. The corresponding activity tags are `minibus.audit_outcome`, `minibus.settlement_operation` and `minibus.settlement_outcome`. For example, a successful audit followed by a completion timeout records a completed audit, a failed completion and one failed processing attempt. MiniBus reports a completed attempt only after all required operations succeed.

SQL outbox dispatch instruments:

- `minibus.sql_outbox.dispatch.batches` with unit `{batch}`
- `minibus.sql_outbox.dispatch.batch_duration` with unit `s`
- `minibus.sql_outbox.dispatch.operations` with unit `{operation}`
- `minibus.sql_outbox.dispatch.operation_duration` with unit `s`

Metric tags intentionally stay bounded for aggregation. Processing metrics use tags such as `minibus.endpoint`, `minibus.message_type`, `minibus.processing_outcome`, `minibus.retry_kind`, `minibus.handler_type`, `minibus.handler_outcome`, `minibus.saga_type`, and `minibus.saga_outcome`. SQL outbox metrics use `minibus.sql_outbox.dispatch_outcome` and `minibus.outbox_operation_kind` when operation kind is known. Metrics do not tag message id, correlation id, causation id, saga correlation id, SQL row id, outgoing transport message id, exception message, dead-letter description, or message body values.

Minimal saga support uses core saga contracts and explicit correlation mappings:

```csharp
public sealed class BillingSagaData : ISagaData
{
    public Guid Id { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public bool InvoiceCreated { get; set; }
}

public sealed class BillingSaga :
    MiniBusSaga<BillingSagaData>,
    IHandleSagaMessages<CreateInvoice>
{
    public override void ConfigureHowToFindSaga(SagaMapper<BillingSagaData> mapper)
    {
        mapper.StartsWith<CreateInvoice>(message => message.InvoiceId);
    }

    public Task Handle(CreateInvoice message, MiniBusContext context, CancellationToken cancellationToken)
    {
        Data.InvoiceCreated = true;
        MarkAsComplete();
        return Task.CompletedTask;
    }
}
```

Register saga mappings explicitly during startup:

```csharp
var sagaRegistry = new SagaRegistry();
sagaRegistry.Register<BillingSaga, BillingSagaData>();

services.AddSingleton(sagaRegistry);
services.AddSingleton<ISagaPersistence, InMemorySagaPersistence>();
services.AddSingleton<SagaInvoker>();
```

`AddMiniBusAzureFunctions` does not register `SagaRegistry` or `SagaInvoker` by default; saga processing is opt-in through `MiniBusProcessorOptions.EnableSagas`. It registers an `UnconfiguredSagaPersistence` placeholder so production apps must choose a real saga store explicitly. `InMemorySagaPersistence` is intended for tests and samples. Production SQL saga persistence is available from `MiniBus.Persistence.Sql`.

### Events that arrive before the saga starts

By default, a continuing message with no matching state is ignored. For a workflow that stays open after its starter, opt individual follow-ups into recovery in `ConfigureHowToFindSaga`.

```csharp
mapper.StartsWith<CreateInvoice>(m => m.InvoiceId)
    .Correlate<InvoiceCreated>(m => m.InvoiceId, MissingSagaPolicy.Retry);
```

For a custom finder use `mapper.FindWith(finder, MissingSagaPolicy.Retry)`. If state is absent, Core throws `MissingSagaException`. The processor applies the endpoint's normal immediate and delayed retry limits. Configure a delay such as `options.Recoverability.DelayedRetries.Add(TimeSpan.FromMinutes(1))` and an endpoint-specific route such as `routes.MapDelayedRetry<InvoiceCreated>("billing-queue")` to give the starter time to commit. Exhaustion dead-letters by default, immediately if no retries are configured.

Recovery repeats the entire delivery, including ordinary handlers and earlier sagas. Enlist effects in the transaction or make them idempotent. Completed records and unmatched continuing `ISagaTimeout` messages are ignored even with retry enabled. Retain completed records through the replay window because after deletion a late event looks like an early one.

## SQL inbox and outbox persistence

SQL inbox/outbox persistence is opt-in through `MiniBus.Persistence.Sql`. The common SQL Server/Azure SQL setup path uses a connection string:

```csharp
services.AddMiniBusAzureFunctions(options =>
{
    options.EndpointName = "Billing";
});

services.AddMiniBusSqlPersistence(
    connectionString,
    options =>
    {
        options.DispatcherBatchSize = 100;
    });
```

Use the `DbConnection` factory overload when the application needs custom connection ownership:

```csharp
services.AddMiniBusSqlPersistence(options =>
{
    options.ConnectionFactory = () => CreateSqlConnection();
    options.DispatcherBatchSize = 100;
});
```

Run every script in `src/MiniBus.Persistence.Sql/Schema/` in filename order before enabling the package. The scripts create and evolve the default `MiniBus` SQL objects for inbox, outbox, deterministic outgoing message ids, and SQL saga state. If the application configures custom SQL schema or table names, adapt the packaged scripts through the application's normal database deployment process.

Configure `options.Persistence.EnableInbox` and `options.Persistence.EnableOutbox` in `AddMiniBusAzureFunctions`. Both default to `true`. Registration and direct processor construction validate the pair. Each processor keeps its mode for its lifetime.

| EnableInbox | EnableOutbox | Behavior with a registered session factory |
| --- | --- | --- |
| true | true | Skip committed duplicates and capture outgoing operations in the outbox. |
| true | false | Skip committed duplicates and dispatch outgoing operations directly. |
| false | false | Bypass the processing session and dispatch directly on every delivery. |
| false | true | Configuration fails. The outbox requires inbox reservation. |

With SQL persistence and the inbox enabled, inject [`ISqlMiniBusCommandFactory`](../MiniBus.Persistence.Sql/README.md#handler-sql-commands) into a handler to enlist business writes in the active transaction.

Without a session factory, all valid settings use direct dispatch without duplicate detection. Direct sends can repeat after failure or rollback. With both switches off, separately registered saga persistence runs without a shared processing transaction.

With the default SQL settings, `MiniBusProcessor` reserves the inbox ID before invoking handlers or sagas. Duplicate messages skip both. Successful processing commits the inbox record, captured outbox operations and saga changes together before completing the received message. A commit exception propagates to the host without completion. A lost commit acknowledgement can leave the outcome unknown until redelivery checks the inbox.

Outgoing operations are at-least-once. The SQL outbox dispatcher claims a bounded batch of pending operations, dispatches them through the configured transport, then marks successful rows dispatched. If a process exits after Service Bus accepts a message but before the row is marked dispatched, the operation can be sent again; receivers should keep idempotent handlers and inbox persistence enabled.

```csharp
var dispatcher = serviceProvider.GetRequiredService<SqlMiniBusOutboxDispatcher>();
await dispatcher.DispatchPendingAsync(cancellationToken);
```

`DispatchPendingAsync(CancellationToken)` dispatches one SQL batch. Use `DispatchPendingBatchesAsync(maxBatches, cancellationToken)` when a dispatcher worker should drain several batches while still keeping the call bounded.

Outbox rows use deterministic outgoing message ids for replay-safe dispatch. Claimed rows become eligible for later dispatch after `OutboxClaimLeaseDuration` expires. SQL cleanup is explicit through application-owned maintenance code.

When SQL persistence is registered and no custom saga persistence has already been registered, it also provides SQL-backed `ISagaPersistence`. Saga rows store serialized saga data, completion state, timestamps, and SQL Server rowversion metadata. Saves and completions use optimistic concurrency; stale updates fail with `SagaPersistenceException` and flow through normal recoverability. During SQL-backed processing, saga persistence uses the active SQL processing session so saga state, inbox state, and outbox operations commit or roll back together. Standalone SQL saga persistence remains available for direct lifecycle access, but it is separate from the atomic message-processing path.

`MiniBus.Persistence.Sql.Tests` runs SQL Server-backed integration coverage through Testcontainers when Podman is available. The test fixture uses a pinned SQL Server 2022 Linux container image and requests `linux/amd64`, which lets Apple Silicon machines run it through Podman’s amd64 emulation. If Podman is unavailable, those tests skip with a clear reason and the normal unit test run still passes. Set `MINIBUS_SQLSERVER_TEST_CONNECTION_STRING` to run the same integration coverage against an external SQL Server/Azure SQL database instead of starting a container.

See the [Podman test setup](../../README.md#sql-integration-tests) for the macOS socket configuration and full-suite command.

## Azure Storage payload persistence and claim-check

`MiniBus.Persistence.AzureStorage` provides Blob-backed payload storage for opaque MiniBus payload bytes. Applications can use it directly through the payload store, or enable optional claim-check/DataBus behavior so large outgoing `Send`, `Publish`, and `Schedule` bodies are stored in Blob Storage and replaced with compact Service Bus claim-check messages.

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

Claim-check behavior is opt-in. Messages whose serialized body is at or below the threshold stay inline. Messages above the threshold are written through the configured Blob payload store, sent with MiniBus claim-check headers, and resolved by `MiniBusProcessor` before deserialization so handlers and sagas still receive the original message contract.

Use the options overload to provide a custom `BlobContainerClient` factory when an application owns Azure SDK client configuration. With the default MiniBus registrations, that delegate is evaluated when the singleton payload store or audit writer is constructed, so the resulting `BlobContainerClient` is normally reused for the lifetime of the service provider rather than recreated for each payload or audit operation. Callers can return a new client if they need custom ownership semantics, but reusing a cached `BlobContainerClient` is usually the better choice when sharing Azure SDK configuration and connection pools across components. The payload store returns MiniBus-owned references and keeps Azure SDK types out of handlers, message contracts, saga data, and handler-facing APIs.

Configure Blob payload retention to exceed the longest expected processing window, including delayed retries, scheduled delivery, and SQL outbox replay. Disabling claim-check stops new outgoing messages from using Blob payload storage, but already queued claim-check messages still require receive-side payload resolution until they are processed or dead-lettered.

## Azure Storage audit blobs

Blob-backed audit writing is opt-in and records processed inbound messages before final completion or dead-letter settlement. Audit records include message identity, correlation metadata, headers, outcome, retry/dead-letter metadata, and inline body or claim-check reference context while keeping handlers independent from Azure SDK types.

```csharp
services.AddMiniBusAzureBlobAudit(
    connectionString,
    auditContainerName: "minibus-audits",
    options =>
    {
        options.AuditBlobNamePrefix = "audits";
        options.AuditRetention = TimeSpan.FromDays(30);
    });
```

Audit write failures are fail-closed: if auditing is enabled and the audit blob cannot be written, MiniBus treats that as a processing failure and does not complete or dead-letter the received message as if auditing had succeeded. Claim-checked messages audit claim-check metadata by default rather than duplicating large resolved payload bytes.

`MiniBus.Persistence.AzureStorage.Tests` runs Blob Storage integration coverage through Testcontainers-backed Azurite when Podman is available. Set `MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING` to run the same tests against a live Azure Storage account.
