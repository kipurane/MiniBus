# MiniBus architecture and production readiness

Reviewed 12 December 2026 against `bdfd23d` and the working tree, including the open [Service Bus inspection change](../openspec/changes/add-service-bus-inspection/proposal.md). This is a snapshot. Track fixes and feature decisions in the [OpenSpec TODO list](../openspec/backlog.md#remaining-feature-backlog).

**Recommendation.** Keep the Azure Functions and Service Bus focus. Fix the SQL package installation blocker before distributing the preview. Before relying on MiniBus for business-critical work, fix outgoing message isolation, settlement and retry behavior, per-attempt dependency lifetimes, saga concurrency and SQL outbox recovery. Verify end-to-end that each distinct operation reaches its destination and repeated deliveries have no extra business effect.

**Follow-up.** The [SQL package check](../eng/verify-sql-package.py) and [outgoing message tests](../tests/MiniBus.AcceptanceTests/OutgoingMessageMetadataTests.cs) cover the fixes for the release blocker and finding 1 below. The [settlement change](../openspec/changes/separate-processing-from-settlement/tasks.md) covers finding 2. The [delayed retry change](../openspec/changes/isolate-delayed-retries/tasks.md) covers finding 3 with local broker tests and opt-in Azure scenarios. The findings describe the original review.

## Findings

### Release blocker

**A fresh SQL package consumer fails to compile.** A Release pack with SDK 11.0.101 succeeded. A clean `net10.0` project referencing only `MiniBus.Persistence.Sql` 0.1.0-preview.1 then produced 157 compiler errors on both SDK 10.0.405 and 11.0.101. Each `.sql` file appeared as `Compile` in `obj/project.assets.json`. The [package path](../src/MiniBus.Persistence.Sql/MiniBus.Persistence.Sql.csproj) produced a doubled separator after `Schema` in the archive and manifest. The restored paths had one separator, so the manifest's `None` rule did not match.

In a disposable copy, setting `PackagePath="contentFiles/any/any/Schema/%(Filename)%(Extension)"` and restoring the rebuilt package into a fresh cache yielded `None` and a successful build. Project-reference tests bypass NuGet content handling.

### High impact

Local probes reproduced the header, completion, dependency lifetime, saga cache and SQL failures below. The retry topology finding still needs verification on a live broker.

1. **New messages can inherit the wrong identity and payload.** [The handler context](../src/MiniBus.AzureFunctions/Processing/MiniBusReceivedMessageContext.cs#L108) copies received headers and removes only type and content metadata. [Message preparation](../src/MiniBus.Core/ClaimCheck/MiniBusClaimCheckMessageTransformer.cs#L114) retains an existing ID and claim-check headers even on an inline child. A local round trip with two direct sends produced two different JSON bodies with the same parent ID. Reading the first child returned the **parent's Blob payload**. An inbox can also skip a distinct sibling as a duplicate. [SQL replay](../src/MiniBus.AzureServiceBus/Dispatching/AzureServiceBusTransportDispatcher.cs#L94) replaces the outgoing ID, but an inherited `MiniBus.OriginalMessageId` still takes [precedence in the inbox](../src/MiniBus.AzureFunctions/Processing/Pipeline/PersistenceBehavior.cs#L90). Retry counters and exception text also travel to unrelated operations. Separate new-operation headers from retry-copy headers. Test direct and outbox send, publish and schedule after a retry, with both inline and offloaded bodies.

2. **A completion failure can repeat successful work.** [MiniBusProcessor.ProcessAsync](../src/MiniBus.AzureFunctions/Processing/MiniBusProcessor.cs#L90) calls completion inside the processing retry block. With no inbox, one immediate retry and a first completion that threw a timeout, a local two-send handler sent four times. With retries exhausted the processor can attempt to dead-letter already processed work. Even the completed metric is recorded before audit and settlement. Separate processing, audit and settlement outcomes. Propagate ambiguous settlement failures to the host without entering the handler loop again. Retain downstream idempotency for broker redelivery.

3. **Delayed retries can disappear or reach healthy subscribers.** [The scheduler](../src/MiniBus.AzureServiceBus/Recoverability/AzureServiceBusDelayedRetryScheduler.cs#L52) reuses the message ID. On a duplicate-detecting entity, reusing the same deduplication key inside its window can make the broker accept and discard the scheduled copy. MiniBus then completes the original. [Microsoft documents this scheduled-message behavior](https://learn.microsoft.com/en-us/azure/service-bus-messaging/duplicate-detection). Separately, [routing](../src/MiniBus.AzureServiceBus/Routing/AzureServiceBusTransportRoutes.cs#L50) prefers an event's publish topic over a scheduled route. One failing subscription can redeliver to every matching subscription. Give each logical retry attempt its own stable transport ID, preserve the original inbox key, and target the failing endpoint. Verify both cases on Service Bus with two subscribers and duplicate detection enabled. These broker outcomes were inferred from code and documented semantics, not observed live.

4. **Scoped handler dependencies can be shared across invocations.** [Registration](../src/MiniBus.AzureFunctions/DependencyInjection/MiniBusAzureFunctionsServiceCollectionExtensions.cs#L29) creates a singleton processor using the root provider. [Handler resolution](../src/MiniBus.Core/Handlers/MessageHandlerInvoker.cs#L21) uses that provider. A transient handler with a scoped dependency saw the same instance across two separate scopes in a local probe. Scope validation rejected resolution. This matters for mutable state and database contexts. Resolve handlers and sagas in a fresh async scope per processing attempt. Test concurrent invocations, retries, cancellation and disposal.

5. **Concurrent first use of a saga can fail.** [SagaInvoker.GetInvokeDelegate](../src/MiniBus.Core/Sagas/SagaInvoker.cs#L91) checks a mutable dictionary and then calls `Add` without synchronization. The [Billing sample](../samples/MiniBus.Samples.Billing.FunctionApp/MiniBusFunctionAppConfiguration.cs) shares the invoker. A local probe synchronized eight first calls per fresh invoker, using the same message type, distinct correlation IDs and a stub store. Across ten rounds, 12 of 80 calls failed, including a duplicate-key exception at line 104 before persistence. This reproduces the race under forced contention. Use thread-safe cache population. [InMemorySagaPersistence](../src/MiniBus.Core/Sagas/InMemorySagaPersistence.cs) also uses unsynchronized state and a static property cache. Keep it confined to isolated tests until concurrent version checks and writes are atomic.

6. **Persistent failures can starve the SQL outbox.** [ClaimBatchAsync](../src/MiniBus.Persistence.Sql/SqlMiniBusOutboxStore.cs#L63) selects the oldest eligible rows. Failure immediately clears the claim. [Bounded drains](../src/MiniBus.Persistence.Sql/SqlMiniBusOutboxDispatcher.cs#L50) stop on a failed batch. With batch size one, three SQL claims of an unresolvable oldest row left the next valid row at zero attempts. A full batch of permanent failures has the same effect at larger sizes. Hosted backoff delays the whole worker. Add per-row next-attempt times, bounded retries and inspectable quarantine. Check that healthy rows progress even during an extended outage.

7. **An expired worker can release a newer claim.** [Status updates](../src/MiniBus.Persistence.Sql/SqlMiniBusOutboxStore.cs#L196) check only the row ID. In SQL, after forcing A's lease to expire, B reclaimed the row. A late failure from A allowed a third claim while B still owned the work. Match updates to a claim token and an undispatched row, detect lost ownership, and test late success and failure. Renewal or smaller batches can reduce overlap. A crash between send and marking success still allows duplicates.

### Medium impact

- **Disabling the inbox bypasses only the initial check.** [PersistenceBehavior](../src/MiniBus.AzureFunctions/Processing/Pipeline/PersistenceBehavior.cs) skips `TryBeginAsync` when `EnableInbox = false`. [Both SQL commit paths](../src/MiniBus.Persistence.Sql/SqlMiniBusPersistenceSession.cs#L123) still insert the inbox row. Calling commit twice in fresh sessions without beginning wrote one row and then raised SQL error 2627. A duplicate can therefore run handlers before failing commit. Define supported inbox/outbox combinations and reject invalid ones at startup.
- **Bad metadata can block the intended recovery path.** [DelayedRetryScheduler](../src/MiniBus.AzureFunctions/Processing/Pipeline/DelayedRetryScheduler.cs) resolves an unknown contract again before scheduling. [Audit creation](../src/MiniBus.AzureFunctions/Processing/Pipeline/MiniBusAuditRecordFactory.cs) parses an invalid claim-check reference again before dead-lettering. Either can throw before settlement. Classify permanent metadata failures, validate nonnegative retry counters and audit malformed inputs with a safe metadata-only record. Test with delayed retries and auditing enabled together.
- **The browser can show stale results.** [The React client](../src/MiniBus.Tooling.Web/ClientApp/src/main.tsx#L25) accepts every list and timeline response. A slow inbox request can overwrite a newer outbox view. The inbox key also omits the endpoint part of the SQL primary key. Cancel superseded work or ignore outdated responses, clear stale selection and test reversed response order with duplicate IDs across endpoints.

## Architecture and guarantees

The strongest design choice is the small [handler interface](../src/MiniBus.Core/Context/MiniBusContext.cs). Core contracts have no Functions or Service Bus dependency. Manual and generated wrappers share one processor. Direct delivery and SQL capture share preparation, including stable contract identities and claim-check. CLI and web readers share tooling contracts separately from message processing.

| Stage | What the application can rely on | What stays outside it |
| --- | --- | --- |
| Receive | Header mapping precedes an attempt. With SQL and the inbox enabled, reservation precedes type resolution, Blob reads and handlers. Duplicates skip business work. | The host owns trigger concurrency, lock renewal and redelivery. A resolved message with no matching handlers or sagas can complete by [design](../openspec/specs/minibus-core/spec.md). |
| Execute | Ordinary handlers run sequentially, then matching sagas. The active SQL session can commit the inbox, saga changes and outgoing operations together. | Direct sends occur during handler execution. Independently opened business transactions, HTTP calls and Blob writes do not roll back with MiniBus. [CreateForTransaction](../src/MiniBus.Persistence.Sql/SqlMiniBusPersistenceSessionFactory.cs) is a lower-level caller-owned option. |
| Finish | The overload taking message actions applies recoverability and settlement. Configured audit writes precede final settlement. | The overload without actions runs one attempt and propagates errors. SQL commit, scheduled retry, audit and broker settlement are separate operations. |
| Dispatch | After commit, a dispatcher can claim stored operations and reuse their deterministic outgoing IDs on replay. | The app must run the dispatcher and retention jobs. Dispatch can race with inbound settlement. Delivery is at least once. No FIFO guarantee follows from claim ordering. |

Keep transport-specific concerns in the adapters. Concentrate header policy in message preparation, scope ownership and settlement in the processor, and claim ownership in SQL. Avoid adding a general middleware interface to expose these internal steps. The most useful new application interface would let business writes join the active SQL transaction without requiring a handler to construct a second persistence session.

## Comparison with NServiceBus and MassTransit

The links describe supported configurations across each product family. Host, transport and persistence choices matter. For example, [NServiceBus documents isolated worker constraints](https://docs.particular.net/nservicebus/hosting/azure-functions-service-bus/). This comparison assesses capabilities, without assuming matching defaults or performance.

| Need | MiniBus today | NServiceBus | MassTransit | Implication for MiniBus |
| --- | --- | --- | --- | --- |
| Hosting and topology | Explicit queue/topic routes and Functions wrappers. The app supplies entities and filters. | [Isolated worker endpoints](https://docs.particular.net/nservicebus/hosting/azure-functions-service-bus/) | [Service Bus topology, concurrency and sessions](https://masstransit.massient.com/configuration/transports/azure-service-bus) | Validate deployed routes, filters and dispatcher configuration first. Add sessions for demonstrated per-key ordering needs. |
| Business data and outgoing operations | SQL consumer inbox/outbox with a manual transaction factory | [Handler storage session](https://docs.particular.net/nservicebus/handlers/accessing-data) and [transactional session outside handlers](https://docs.particular.net/nservicebus/transactional-session/) | [Consumer Outbox and Bus Outbox](https://masstransit.massient.com/configuration/middleware/outbox) | Support atomic handler writes and an HTTP or worker producer without a synthetic incoming message. |
| Dependency outage | Fixed immediate count and delay list, then DLQ or propagation | [Unrecoverable exceptions and automatic rate limiting](https://docs.particular.net/nservicebus/recoverability/) | [Retry filters](https://masstransit.massient.com/concepts/exceptions), [redelivery](https://masstransit.massient.com/configuration/middleware/redelivery) and [kill switch](https://masstransit.massient.com/configuration/middleware/kill-switch) | Skip deterministic failures and bound retry pressure when SQL or downstream systems are unavailable. |
| Out-of-order workflows | SQL optimistic concurrency and scheduled timeouts. A non-starting message with no saga returns silently. | [Saga-not-found handler](https://docs.particular.net/nservicebus/sagas/saga-not-found) | [State machines](https://masstransit.massient.com/concepts/saga-state-machines) and [missing-instance redelivery](https://masstransit.massient.com/configuration/middleware/redelivery) | Distinguish late timeouts from events that arrived before the starter. Offer bounded redelivery and diagnostics. |
| Testing | Direct handler helpers plus repository-specific acceptance fixtures | [Saga scenario tests](https://docs.particular.net/nservicebus/testing/saga-scenario-testing) | [Saga test harness](https://masstransit.massient.com/guides/unit-testing/saga) | Package a processor harness with controllable time, replay, settlement and fault injection. |
| Failed-message operations | SQL timelines, metadata-only broker peek in CLI, application-configured drain | [ServicePulse monitoring](https://docs.particular.net/servicepulse/intro-failed-messages) and [manual retries](https://docs.particular.net/servicepulse/intro-failed-message-retries) | [Error queues and fault events](https://masstransit.massient.com/concepts/exceptions) | Surface oldest pending age, quarantined work and retry history before adding audited replay. |
| Request and reply | Send, publish and schedule with correlation | [Reply to sender](https://docs.particular.net/nservicebus/messaging/reply-to-a-message) | [Request clients and typed responses](https://masstransit.massient.com/concepts/requests) | Defer until a request workflow needs deadlines, fault replies and late-response handling. |

For a team choosing today, MiniBus fits a controlled Azure pilot where the team owns routes, infrastructure and dispatch. Evaluate NServiceBus first when operator-led recovery and shared business transactions are decisive. Evaluate MassTransit first when the workflow depends on configurable transport topology, request clients or state machines. Run the same failure scenarios against each candidate using the intended host and persistence provider.

## Bottlenecks and how to measure them

### Production

**Single-worker SQL observation.** A temporary Release-mode .NET 10 probe used SQL Server 2022 CU14 in local Podman, read-committed snapshot enabled, the shipped schema and a single dispatcher. Each iteration committed 100 empty command bodies in one session, then timed one `DispatchPendingAsync` call including SQL claim and status updates. A stub awaited `Task.Delay` per send. After one warm-up batch, three alternating runs per delay produced the following elapsed times.

| Requested delay per send | Drain times for 100 operations | Median |
| --- | --- | --- |
| 0 ms | 74, 106, 81 ms | 81 ms |
| 10 ms | 1,748, 1,495, 1,556 ms | 1,556 ms |

The [dispatch loop](../src/MiniBus.Persistence.Sql/SqlMiniBusOutboxDispatcher.cs#L82) awaits every send and status update in sequence. Even 10 ms of simulated delay adds at least a second per 100 sends before timer overhead and SQL work. These are local timings with synthetic latency. They do not predict Azure throughput or compare framework speeds.

| Pressure point | What to measure or change |
| --- | --- |
| Slow sends and accumulating backlog | Record incoming operations/s, successful dispatches/s, oldest undispatched age, claim-to-last-update p99 and lease expirations. Compare with the [defaults](../src/MiniBus.Persistence.Sql/MiniBusSqlPersistenceOptions.cs) of 100 rows and five minutes. Fix lease ownership first, then test bounded parallel sends and batched SQL updates with partial failures. |
| Long SQL transactions | The inbox transaction can span Blob download, all handlers, saga work, outgoing Blob upload and one INSERT per operation. Measure transaction time, lock waits, pool waits and rollbacks. Compare inline and offloaded bodies and 1 vs 100 operations. Keep business work short and track orphaned uploads after rollback. |
| Payloads and audit | [Payload writes](../src/MiniBus.Persistence.AzureStorage/BlobMiniBusPayloadStore.cs#L71) and [audit writes](../src/MiniBus.Persistence.AzureStorage/BlobMiniBusAuditWriter.cs#L46) each check container creation. JSON serialization and download materialize whole bodies. Measure storage calls, allocations and audit latency with realistic payloads. Validate retention across scheduling, retries and replay. |
| Hot sagas and outages | Compare unique keys with a single shared key, track version conflicts, retries per delivery and time to settlement. Sweep host concurrency against connection-pool capacity. Include cold starts and a slow dependency. An immediate retry repeats the entire attempt. |
| Growing SQL history and tooling | [Timeline reads](../src/MiniBus.Tooling.Sql/SqlMiniBusToolingReader.cs#L358) run up to three queries. Inbox correlation lookup can parse JSON and lacks a dedicated correlation index. Limits have no upper bound. Compare query plans, logical reads and p95 on representative history before adding indexes, paging and bounded limits. Schedule cleanup explicitly. |

First establish an application latency and recovery target. At steady load and after a burst, verify that backlog age returns to baseline, every expected logical operation arrives and duplicate deliveries have no extra business effect. Repeat with a worker crash after broker acceptance, an expired lease and a permanently bad row.

### Development

- **Feedback time.** The [only workflow](../.github/workflows/live-azure-servicebus-tests.yml) requests live Azure on pushes and pull requests to main and checks a protected secret. Ordinary pull requests need a fast, credential-free build and test path. Split container, emulator and explicitly authorized live runs. Measure clean and warm build times, test duration and unexpected skips.
- **Configuration drift.** The template, sample, generated wrappers, processor and separate dispatcher depend on matching contracts, routes, manual settlement and schema. [Analyzers](../src/MiniBus.Analyzers/MiniBusDiagnosticDescriptors.cs) check visible code. Add startup checks for missing handlers, scheduler routes, SQL scripts, identity mappings and dispatch ownership. Smoke-test a generated project from packed artifacts.
- **Packaging.** [Web pack and publish](../src/MiniBus.Tooling.Web/MiniBus.Tooling.Web.csproj) use `npm install` only if `node_modules` is absent. A stale dependency tree can survive a lockfile change. Use locked installs in CI and verify packaged assets and [consumer builds](#release-blocker).

## Review of the open inspection change

### Standards

The public [CLI entry point](../src/MiniBus.Tooling.Cli/MiniBusToolingCliProgram.cs) correctly branches before SQL setup. [CLI tests](../tests/MiniBus.Tooling.Cli.Tests/MiniBusBrokerCliTests.cs) use that path for an invalid limit, while success and settings tests call the internal broker runner. This leaves [task 2.1](../openspec/changes/add-service-bus-inspection/tasks.md) only partially verified. The [CLI](../src/MiniBus.Tooling.Cli/MiniBusBrokerCli.cs) also uses synchronous output despite the [async convention](../openspec/project.md#212-async). The backlog now distinguishes CLI inspection from deferred browser support.

Two design suggestions would simplify further changes. Pair each inventory query with its formatter to avoid different default branches, and distinguish queue from subscription targets explicitly.

### Spec

Check three cases against the [inspection requirements](../openspec/changes/add-service-bus-inspection/specs/tooling-local-operations/spec.md) before relying on broker diagnostics.

- [Inventory](../src/MiniBus.Tooling.AzureServiceBus/AzureServiceBusInventoryReader.cs) trusts numeric SDK counts. The [queue](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.20.1/sdk/servicebus/Azure.Messaging.ServiceBus/src/Administration/QueueRuntimePropertiesExtensions.cs#L69-L88) and [subscription](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.20.1/sdk/servicebus/Azure.Messaging.ServiceBus/src/Administration/SubscriptionRuntimePropertiesExtensions.cs#L65-L84) parsers assign counts only when fields exist. Verify whether a successful response missing counts is distinguishable from a reported zero.
- [Diagnostics](../src/MiniBus.Tooling.AzureServiceBus/ServiceBusInspectionDiagnostics.cs) miss busy and wrapped gateway errors from the [SDK](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.20.1/sdk/servicebus/Azure.Messaging.ServiceBus/src/Administration/HttpRequestAndResponse.cs#L100-L111). Exercise these exception shapes without exposing raw errors.
- [Peek](../src/MiniBus.Tooling.AzureServiceBus/AzureServiceBusDeadLetterReader.cs#L30) reads only the broker correlation property and primary type header. Test header-only correlation and the processor's subject and enclosed-type fallbacks while retaining the metadata allowlist.

The standards review identified two outstanding checks, led by public entry-point coverage. The three spec checks are led by distinguishing unknown counts from real zeros.

## Verification scope

Reviewed the package graph, runtime paths, SQL schema, storage, tooling providers and clients, developer tools, templates, sample composition, tests, CI and relevant OpenSpec requirements. Sampled implementation and tests by risk. The local probes used synthetic messages, recording doubles and disposable SQL databases. They are reproduction notes for future regression tests.

The solution run with Podman SQL Server and Azurite had **537 passed, 10 live Azure skipped, 3 failed**. All three failures were [emulator availability checks](../tests/MiniBus.AcceptanceTests/ServiceBusEmulatorBillingWorkflowTests.cs#L505) reported as `$XunitDynamicSkip$` failures with the emulator offline. The [filtered rerun](../tests/MiniBus.AcceptanceTests/README.md#running-without-the-emulator) passed all 537 remaining local tests with the same ten live skips.

TypeScript and Vite built separately using installed dependencies. Release pack used `SkipClientBuild=true`. All 14 packages contained their repository READMEs. The packaged web assets matched the fresh build, and the four SQL scripts matched their source files. No live broker, running Functions host, production workload, long-duration stress test or third-party benchmark was used.
