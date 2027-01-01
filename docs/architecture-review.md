# MiniBus architecture and production readiness

## Current status

The latest static review covers [d3b92a0](https://github.com/kipurane/MiniBus/commit/d3b92a0e21ef672ac720c8bf4c9f0286298189fc). Review the [SQL upgrade and open findings](#architecture-follow-ups) before deploying. The verification links below cover earlier fixes.

### Earlier reliability fixes

Reviewed against [80213b0](https://github.com/kipurane/MiniBus/commit/80213b0d1acb33a005b1525181365b0bdb003ed6) on 18 December 2026.

MiniBus is a preview for teams that own their Azure Functions hosts, Service Bus topology and SQL dispatchers. The SQL packaging blocker and all seven high-impact findings from the original review have fixes in the repository. The [production reliability backlog](https://github.com/kipurane/MiniBus/blob/main/openspec/backlog.md#production-reliability) tracks verification and remaining work.

| Original finding | What changed | Evidence |
| --- | --- | --- |
| SQL package installation | Schema scripts restore as content. | [Fresh package consumer check](https://github.com/kipurane/MiniBus/blob/main/eng/verify-sql-package.py) |
| 1. Outgoing messages | Each child gets its own identity and payload metadata. | [Acceptance tests](https://github.com/kipurane/MiniBus/blob/main/tests/MiniBus.AcceptanceTests/OutgoingMessageMetadataTests.cs) |
| 2. Completion failure | Settlement errors propagate to the host without repeating the handler inside the retry loop. | [Settlement tests](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/separate-processing-from-settlement/tasks.md) |
| 3. Delayed retries | Each scheduled attempt gets a stable broker ID and failed subscribers use endpoint-owned queues. | [Local and opt-in Azure scenarios](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/isolate-delayed-retries/tasks.md) |
| 4. Scoped dependencies | Every processing attempt has its own async scope. | [Scope validation](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/scope-processing-attempts/tasks.md) |
| 5. Saga concurrency | Concurrent first use and in-memory state access are protected. | [Concurrency tests](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/protect-concurrent-saga-access/tasks.md#verification) |
| 6. Outbox starvation | Failed rows back off independently and enter quarantine after the configured limit. | [SQL progress tests](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/bound-sql-outbox-retries/tasks.md#verification) |
| 7. Expired claims | A worker must still own the claim token to record success or failure. | [Overlapping worker tests](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/protect-sql-outbox-claims/tasks.md#verification) |

Two medium-impact issues also have fixes. The processor validates [inbox and outbox modes](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/define-persistence-modes/tasks.md) and skips retries for [permanent failures](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/harden-processing-recovery/tasks.md).

**Before deploying**, stop processors, writers and dispatchers and apply the [SQL upgrade scripts](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Persistence.Sql/README.md#setup) in order. Monitor quarantined rows and size leases for slow batches. A crash after broker acceptance can still cause duplicate delivery. Test idempotency, settlement failure and subscriber isolation in your own topology. The [live Azure suite](https://github.com/kipurane/MiniBus/blob/main/tests/MiniBus.AzureServiceBus.IntegrationTests/README.md) requires explicit opt-in.

**Broker diagnostics.** The CLI lists broker entities and available counts. Both the CLI and [web UI](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Tooling.Web/README.md#dead-letter-samples) can sample dead-letter metadata without settling messages. The browser highlights exact correlation matches in the sample. A missing match leaves delivery status uncertain.

**Browser results.** [Tooling Web](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Tooling.Web/README.md) now ignores superseded list and timeline responses and distinguishes inbox rows by endpoint and message ID. See the [regression tests](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Tooling.Web/ClientApp/src/App.test.tsx).

[Startup validation](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.AzureFunctions/README.md#validate-endpoint-configuration-at-startup) is available. Use [minibus health](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Tooling.Cli/README.md#operational-health) to check backlog and dispatch progress.

## Processing and recovery

With SQL inbox and outbox enabled, the Functions processor owns the processing attempt. SQL commits before the processor completes the incoming delivery. Dispatch can begin as soon as the transaction commits.

```text
Service Bus delivery → Functions processor
  ├─ SQL transaction
  │    Reserve inbox key → duplicate? Skip handlers and complete delivery
  │    New key → handlers and sagas → commit inbox, enlisted writes and outbox
  ├─ After commit → complete delivery
  └─ On processing failure → retry or dead-letter according to policy

Committed outbox → dispatcher → send to broker → record dispatch in SQL
Dead letter → authorized operator → preview and confirm → journal intent
            → send replacement → journal acknowledgement → settle original
```

A failed completion can cause redelivery. A retained inbox key prevents repeating committed work. A failed dispatch update can cause a second send with the same stored outgoing ID. External calls and independently opened SQL transactions remain outside this protection. The [recovery guide](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Tooling.AzureServiceBus/README.md#reconcile-interrupted-recovery) explains how to distinguish an uncertain send from an acknowledged send awaiting settlement.

## Architecture follow-ups

Two high-priority findings from the static review have fixes. [Migration 006](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Persistence.Sql/README.md#setup) gives inbox and saga keys exact comparisons across database collations. Handler-generated IDs now preserve field boundaries for inputs containing pipes. Review [reprocessing compatibility](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Persistence.Sql/README.md#identity-constraints) before replaying historical inputs.

The [OpenSpec backlog](https://github.com/kipurane/MiniBus/blob/main/openspec/backlog.md#architecture-review-follow-ups) tracks verification and these remaining findings.

| Priority | Finding | Current impact |
| --- | --- | --- |
| Medium | Showcase submission | `Workflow.Act` previously recorded the order before the seeder sent it. A failed send could leave the presenter unable to place another order. The showcase now commits the order and send together. See [submission troubleshooting](https://github.com/kipurane/MiniBus/blob/main/samples/MiniBus.Samples.Showcase/README.md#if-an-order-stays-in-processing). |
| Medium | Journal coupling | Resolved. The showcase reads authorized tooling status and checks settlement and reservation separately. |
| Medium | Processor ownership | `MiniBusProcessor` composes pipeline behaviors in Azure Functions. A second host would need to reuse or reproduce that orchestration. Revisit placement when another host has concrete requirements. |

## Original findings from 12 December 2026

The following reproductions describe the original review of `bdfd23d` plus the Service Bus inspection work committed as [`00cabd3`](https://github.com/kipurane/MiniBus/commit/00cabd39064f67ad7e3790fb7c21044ec9ac4164). Source links in the reproductions point to that snapshot. See the [status table](#current-status) for the fixes.

### Release blocker

**A fresh SQL package consumer fails to compile.** A Release pack with SDK 11.0.101 succeeded. A clean `net10.0` project referencing only `MiniBus.Persistence.Sql` 0.1.0-preview.1 then produced 157 compiler errors on both SDK 10.0.405 and 11.0.101. Each `.sql` file appeared as `Compile` in `obj/project.assets.json`. The [package path](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.Sql/MiniBus.Persistence.Sql.csproj) produced a doubled separator after `Schema` in the archive and manifest. The restored paths had one separator, so the manifest's `None` rule did not match.

In a disposable copy, setting `PackagePath="contentFiles/any/any/Schema/%(Filename)%(Extension)"` and restoring the rebuilt package into a fresh cache yielded `None` and a successful build. Project-reference tests bypass NuGet content handling.

### High impact

Local probes reproduced the header, completion, dependency lifetime, saga cache and SQL failures below. The retry topology finding still needs verification on a live broker.

1. **New messages can inherit the wrong identity and payload.** [The handler context](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureFunctions/Processing/MiniBusReceivedMessageContext.cs#L108) copies received headers and removes only type and content metadata. [Message preparation](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Core/ClaimCheck/MiniBusClaimCheckMessageTransformer.cs#L114) retains an existing ID and claim-check headers even on an inline child. A local round trip with two direct sends produced two different JSON bodies with the same parent ID. Reading the first child returned the **parent's Blob payload**. An inbox can also skip a distinct sibling as a duplicate. [SQL replay](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureServiceBus/Dispatching/AzureServiceBusTransportDispatcher.cs#L94) replaces the outgoing ID, but an inherited `MiniBus.OriginalMessageId` still takes [precedence in the inbox](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureFunctions/Processing/Pipeline/PersistenceBehavior.cs#L90). Retry counters and exception text also travel to unrelated operations. Separate new-operation headers from retry-copy headers. Test direct and outbox send, publish and schedule after a retry, with both inline and offloaded bodies.

2. **A completion failure can repeat successful work.** [MiniBusProcessor.ProcessAsync](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureFunctions/Processing/MiniBusProcessor.cs#L90) calls completion inside the processing retry block. With no inbox, one immediate retry and a first completion that threw a timeout, a local two-send handler sent four times. With retries exhausted the processor can attempt to dead-letter already processed work. Even the completed metric is recorded before audit and settlement. Separate processing, audit and settlement outcomes. Propagate ambiguous settlement failures to the host without entering the handler loop again. Retain downstream idempotency for broker redelivery.

3. **Delayed retries can disappear or reach healthy subscribers.** [The scheduler](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureServiceBus/Recoverability/AzureServiceBusDelayedRetryScheduler.cs#L52) reuses the message ID. On a duplicate-detecting entity, reusing the same deduplication key inside its window can make the broker accept and discard the scheduled copy. MiniBus then completes the original. [Microsoft documents this scheduled-message behavior](https://learn.microsoft.com/en-us/azure/service-bus-messaging/duplicate-detection). Separately, [routing](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureServiceBus/Routing/AzureServiceBusTransportRoutes.cs#L50) prefers an event's publish topic over a scheduled route. One failing subscription can redeliver to every matching subscription. Give each logical retry attempt its own stable transport ID, preserve the original inbox key, and target the failing endpoint. Verify both cases on Service Bus with two subscribers and duplicate detection enabled. These broker outcomes were inferred from code and documented semantics, not observed live.

4. **Scoped handler dependencies can be shared across invocations.** [Registration](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureFunctions/DependencyInjection/MiniBusAzureFunctionsServiceCollectionExtensions.cs#L29) creates a singleton processor using the root provider. [Handler resolution](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Core/Handlers/MessageHandlerInvoker.cs#L21) uses that provider. A transient handler with a scoped dependency saw the same instance across two separate scopes in a local probe. Scope validation rejected resolution. This matters for mutable state and database contexts. Resolve handlers and sagas in a fresh async scope per processing attempt. Test concurrent invocations, retries, cancellation and disposal.

5. **Concurrent first use of a saga can fail.** [SagaInvoker.GetInvokeDelegate](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Core/Sagas/SagaInvoker.cs#L91) checks a mutable dictionary and then calls `Add` without synchronization. The [Billing sample](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/samples/MiniBus.Samples.Billing.FunctionApp/MiniBusFunctionAppConfiguration.cs) shares the invoker. A local probe synchronized eight first calls per fresh invoker, using the same message type, distinct correlation IDs and a stub store. Across ten rounds, 12 of 80 calls failed, including a duplicate-key exception at line 104 before persistence. This reproduces the race under forced contention. Use thread-safe cache population. [InMemorySagaPersistence](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Core/Sagas/InMemorySagaPersistence.cs) also uses unsynchronized state and a static property cache. The [concurrency fix and regression tests](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/protect-concurrent-saga-access/tasks.md#verification) now cover both races. In-memory persistence remains intended for tests and samples.

6. **Persistent failures can starve the SQL outbox.** [ClaimBatchAsync](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.Sql/SqlMiniBusOutboxStore.cs#L63) selects the oldest eligible rows. Failure immediately clears the claim. [Bounded drains](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.Sql/SqlMiniBusOutboxDispatcher.cs#L50) stop on a failed batch. With batch size one, three SQL claims of an unresolvable oldest row left the next valid row at zero attempts. A full batch of permanent failures has the same effect at larger sizes. Hosted backoff delays the whole worker. Add per-row next-attempt times, bounded retries and inspectable quarantine. Check that healthy rows progress even during an extended outage.

7. **An expired worker can release a newer claim.** [Status updates](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.Sql/SqlMiniBusOutboxStore.cs#L196) check only the row ID. In SQL, after forcing A's lease to expire, B reclaimed the row. A late failure from A allowed a third claim while B still owned the work. Match updates to a claim token and an undispatched row, detect lost ownership, and test late success and failure. Renewal or smaller batches can reduce overlap. A crash between send and marking success still allows duplicates.

### Medium impact

- **Disabling the inbox previously bypassed only the initial check.** A duplicate could run handlers before [SQL commit](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.Sql/SqlMiniBusPersistenceSession.cs#L123) failed with error 2627. The [processor settings](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.AzureFunctions/README.md#sql-inbox-and-outbox-persistence) now reject outbox-only configuration and bypass the session when both switches are off. [SQL verification](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/define-persistence-modes/tasks.md#verification) covers both transaction owners.
- **Bad metadata can block the intended recovery path.** [DelayedRetryScheduler](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureFunctions/Processing/Pipeline/DelayedRetryScheduler.cs) resolves an unknown contract again before scheduling. [Audit creation](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.AzureFunctions/Processing/Pipeline/MiniBusAuditRecordFactory.cs) parses an invalid claim-check reference again before dead-lettering. Either can throw before settlement. Classify permanent metadata failures, validate nonnegative retry counters and audit malformed inputs with a safe metadata-only record. The [recovery change](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/harden-processing-recovery/tasks.md) covers these cases with delayed retries and auditing enabled together.
- **The browser can show stale results.** [The React client](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Tooling.Web/ClientApp/src/main.tsx#L25) accepts every list and timeline response. A slow inbox request can overwrite a newer outbox view. The inbox key also omits the endpoint part of the SQL primary key. Cancel superseded work or ignore outdated responses, clear stale selection and test reversed response order with duplicate IDs across endpoints.

## Architecture and guarantees

The strongest design choice is the small [handler interface](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Core/Context/MiniBusContext.cs). Core contracts have no Functions or Service Bus dependency. Manual and generated wrappers share one processor. Direct delivery and SQL capture share preparation, including stable contract identities and claim-check. CLI and web readers share tooling contracts separately from message processing.

| Stage | What the application can rely on | What stays outside it |
| --- | --- | --- |
| Receive | Header mapping precedes an attempt. With SQL and the inbox enabled, reservation precedes type resolution, Blob reads and handlers. Duplicates skip business work. | The host owns trigger concurrency, lock renewal and redelivery. A resolved message with no matching handlers or sagas can complete by [design](https://github.com/kipurane/MiniBus/blob/main/openspec/specs/minibus-core/spec.md). |
| Execute | Ordinary handlers run sequentially, then matching sagas. With the SQL inbox enabled, handlers can use `ISqlMiniBusCommandFactory` to enlist business writes in the same transaction as the inbox, saga changes and any captured outbox operations. | Direct sends occur during handler execution. Independently opened business transactions, HTTP calls and Blob writes do not roll back with MiniBus. [CreateForTransaction](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.Sql/SqlMiniBusPersistenceSessionFactory.cs) is a lower-level caller-owned option. |
| Produce outside a handler | An HTTP endpoint or worker can use [SqlMiniBusOutboxWriter](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Persistence.Sql/README.md#http-requests-and-workers) to enqueue operations in its own SQL transaction without an inbox row. | The caller commits or rolls back and must deduplicate repeated requests. Unkeyed enqueues create fresh IDs. Keyed retries reuse the original ID during the retention period. A polling dispatcher must include the producing endpoint. |
| Finish | The overload taking message actions applies recoverability and settlement. Configured audit writes precede final settlement. | The overload without actions runs one attempt and propagates errors. SQL commit, scheduled retry, audit and broker settlement are separate operations. |
| Dispatch | After commit, a dispatcher can claim stored operations and reuse their deterministic outgoing IDs on replay. | The app must run the dispatcher and retention jobs. Dispatch can race with inbound settlement. Delivery is at least once. No FIFO guarantee follows from claim ordering. |

Keep transport-specific concerns in the adapters. Concentrate header policy in message preparation, scope ownership and settlement in the processor, and claim ownership in SQL. Avoid adding a general middleware interface to expose these internal steps. Handlers can now use [scoped SQL commands](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.Persistence.Sql/README.md#handler-sql-commands) to join the active transaction.

## Comparison with NServiceBus and MassTransit

The links describe supported configurations across each product family. Host, transport and persistence choices matter. For example, [NServiceBus documents isolated worker constraints](https://docs.particular.net/nservicebus/hosting/azure-functions-service-bus/). This comparison assesses capabilities, without assuming matching defaults or performance.

| Need | MiniBus today | NServiceBus | MassTransit | Implication for MiniBus |
| --- | --- | --- | --- | --- |
| Hosting and topology | Explicit queue/topic routes and Functions wrappers. The app supplies entities and filters. | [Isolated worker endpoints](https://docs.particular.net/nservicebus/hosting/azure-functions-service-bus/) | [Service Bus topology, concurrency and sessions](https://masstransit.massient.com/configuration/transports/azure-service-bus) | Validate deployed routes, filters and dispatcher configuration first. Add sessions for demonstrated per-key ordering needs. |
| Business data and outgoing operations | Scoped SQL commands for handlers and a caller-owned SQL transaction for producers | [Handler storage session](https://docs.particular.net/nservicebus/handlers/accessing-data) and [transactional session outside handlers](https://docs.particular.net/nservicebus/transactional-session/) | [Consumer Outbox and Bus Outbox](https://masstransit.massient.com/configuration/middleware/outbox) | Test rollback in both paths and duplicate requests after an uncertain commit. |
| Dependency outage | Permanent failure classification, bounded immediate retries and delayed attempts, then DLQ or propagation | [Unrecoverable exceptions and automatic rate limiting](https://docs.particular.net/nservicebus/recoverability/) | [Retry filters](https://masstransit.massient.com/concepts/exceptions), [redelivery](https://masstransit.massient.com/configuration/middleware/redelivery) and [kill switch](https://masstransit.massient.com/configuration/middleware/kill-switch) | Measure retry pressure when SQL or downstream systems are unavailable. |
| Out-of-order workflows | Missing state defaults to ignore. [Opt in to retry](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.AzureFunctions/README.md#events-that-arrive-before-the-saga-starts) for early follow-ups. Completed sagas and unmatched continuing timeouts are skipped. | [Saga-not-found handler](https://docs.particular.net/nservicebus/sagas/saga-not-found) | [State machines](https://masstransit.massient.com/concepts/saga-state-machines) and [missing-instance redelivery](https://masstransit.massient.com/configuration/middleware/redelivery) | Set a bounded retry window. The entire delivery can repeat. Retain completed records through the replay window. |
| Testing | Direct handler helpers and a packaged [ProcessorHarness](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.AzureFunctions.Testing/README.md) with a controllable clock, explicit redelivery and fault injection | [Saga scenario tests](https://docs.particular.net/nservicebus/testing/saga-scenario-testing) | [Saga test harness](https://masstransit.massient.com/guides/unit-testing/saga) | Use the harness for retry, timeout and settlement scenarios. Verify SQL rollback, broker locks and concurrency in integration tests. |
| Failed-message operations | SQL timelines and read-only dead-letter samples in CLI and web UI, broker inventory in CLI | [ServicePulse monitoring](https://docs.particular.net/servicepulse/intro-failed-messages) and [manual retries](https://docs.particular.net/servicepulse/intro-failed-message-retries) | [Error queues and fault events](https://masstransit.massient.com/concepts/exceptions) | Surface oldest pending age, quarantined work and retry history before adding audited replay. |
| Request and reply | Send, publish and schedule with correlation | [Reply to sender](https://docs.particular.net/nservicebus/messaging/reply-to-a-message) | [Request clients and typed responses](https://masstransit.massient.com/concepts/requests) | Defer until a request workflow needs deadlines, fault replies and late-response handling. |

For a team choosing today, MiniBus fits a controlled Azure pilot where the team owns routes, infrastructure and dispatch. Evaluate NServiceBus first when operator-led failed-message recovery is decisive. Evaluate MassTransit first when the workflow depends on configurable transport topology, request clients or state machines. Run the same failure scenarios against each candidate using the intended host and persistence provider.

## Bottlenecks and how to measure them

### Production

The [delivery baseline](delivery-benchmark.md) measures direct sends and SQL outbox delivery through broker settlement under steady load, bursts and injected failures.

**Single-worker SQL observation.** A temporary Release-mode .NET 10 probe used SQL Server 2022 CU14 in local Podman, read-committed snapshot enabled, the shipped schema and a single dispatcher. Each iteration committed 100 empty command bodies in one session, then timed one `DispatchPendingAsync` call including SQL claim and status updates. A stub awaited `Task.Delay` per send. After one warm-up batch, three alternating runs per delay produced the following elapsed times.

| Requested delay per send | Drain times for 100 operations | Median |
| --- | --- | --- |
| 0 ms | 74, 106, 81 ms | 81 ms |
| 10 ms | 1,748, 1,495, 1,556 ms | 1,556 ms |

The [dispatch loop](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.Sql/SqlMiniBusOutboxDispatcher.cs#L82) awaits every send and status update in sequence. Even 10 ms of simulated delay adds at least a second per 100 sends before timer overhead and SQL work. These are local timings with synthetic latency. They do not predict Azure throughput or compare framework speeds.

| Pressure point | What to measure or change |
| --- | --- |
| Slow sends and accumulating backlog | Record incoming operations/s, successful dispatches/s, oldest undispatched age, claim-to-last-update p99 and lease expirations. Compare with the [defaults](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.Sql/MiniBusSqlPersistenceOptions.cs) of 100 rows and five minutes. Track lost claims and test bounded parallel sends and batched SQL updates with partial failures. |
| Long SQL transactions | The inbox transaction can span Blob download, all handlers, saga work, outgoing Blob upload and one INSERT per operation. Measure transaction time, lock waits, pool waits and rollbacks. Compare inline and offloaded bodies and 1 vs 100 operations. Keep business work short and track orphaned uploads after rollback. |
| Payloads and audit | [Payload writes](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.AzureStorage/BlobMiniBusPayloadStore.cs#L71) and [audit writes](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Persistence.AzureStorage/BlobMiniBusAuditWriter.cs#L46) each check container creation. JSON serialization and download materialize whole bodies. Measure storage calls, allocations and audit latency with realistic payloads. Validate retention across scheduling, retries and replay. |
| Hot sagas and outages | Compare unique keys with a single shared key, track version conflicts, retries per delivery and time to settlement. Sweep host concurrency against connection-pool capacity. Include cold starts and a slow dependency. An immediate retry repeats the entire attempt. |
| Growing SQL history and tooling | [Timeline reads](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Tooling.Sql/SqlMiniBusToolingReader.cs#L358) run up to three queries. Inbox correlation lookup can parse JSON and lacks a dedicated correlation index. Limits have no upper bound. Compare query plans, logical reads and p95 on representative history before adding indexes, paging and bounded limits. Schedule cleanup explicitly. |

First establish an application latency and recovery target. At steady load and after a burst, verify that backlog age returns to baseline, every expected logical operation arrives and duplicate deliveries have no extra business effect. Repeat with a worker crash after broker acceptance, an expired lease and a permanently bad row.

### Development

- **Contract upgrades.** [Compatibility tests](https://github.com/kipurane/MiniBus/blob/main/tests/MiniBus.AcceptanceTests/ContractCompatibilityTests.cs) exercise older queued JSON, SQL outbox replay and updates to existing saga state. Aliases resolve message names. They cannot convert incompatible JSON or change the SQL saga type key. [Deploy compatible readers first](https://github.com/kipurane/MiniBus/blob/main/README.md#upgrading-a-contract) and test stored payloads before changing writers.
- **Feedback time.** Run `python3 eng/verify.py quick` for the [offline checks](https://github.com/kipurane/MiniBus/blob/main/.github/workflows/verify.yml). The [integration workflow](https://github.com/kipurane/MiniBus/blob/main/.github/workflows/integration.yml) exercises local services separately. [Live Azure tests](https://github.com/kipurane/MiniBus/blob/main/.github/workflows/live-azure-servicebus-tests.yml) require manual dispatch.
- **Configuration drift.** [Analyzers](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Analyzers/MiniBusDiagnosticDescriptors.cs) check visible code. Verify routes, manual settlement and schema with the [isolated Aspire workflow](https://github.com/kipurane/MiniBus/blob/main/samples/MiniBus.Samples.AppHost/README.md#automated-verification). Enable [startup checks](https://github.com/kipurane/MiniBus/blob/main/src/MiniBus.AzureFunctions/README.md#validate-endpoint-configuration-at-startup) for missing handlers and dispatcher ownership.
- **Packaging.** Run `python3 eng/verify.py release` to check clean and incremental packages, locked client installs, packaged assets and fresh consumers. See the [verification guide](https://github.com/kipurane/MiniBus/blob/main/README.md#verification-command) for prerequisites and reporting.

## Original Service Bus inspection review

### Standards

The public [CLI entry point](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Tooling.Cli/MiniBusToolingCliProgram.cs) correctly branches before SQL setup. [CLI tests](https://github.com/kipurane/MiniBus/blob/main/tests/MiniBus.Tooling.Cli.Tests/MiniBusBrokerCliTests.cs) use that path for an invalid limit, while success and settings tests call the internal broker runner. This leaves [task 2.1](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/add-service-bus-inspection/tasks.md) only partially verified. The [CLI](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Tooling.Cli/MiniBusBrokerCli.cs) also uses synchronous output despite the [async convention](https://github.com/kipurane/MiniBus/blob/main/openspec/project.md#212-async). At the time of this review, browser support was deferred. See [current status](#current-status) for the shipped capabilities.

Two design suggestions would simplify further changes. Pair each inventory query with its formatter to avoid different default branches, and distinguish queue from subscription targets explicitly.

### Spec

Check three cases against the [inspection requirements](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/add-service-bus-inspection/specs/tooling-local-operations/spec.md) before relying on broker diagnostics.

- [Inventory](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Tooling.AzureServiceBus/AzureServiceBusInventoryReader.cs) trusts numeric SDK counts. The [queue](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.20.1/sdk/servicebus/Azure.Messaging.ServiceBus/src/Administration/QueueRuntimePropertiesExtensions.cs#L69-L88) and [subscription](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.20.1/sdk/servicebus/Azure.Messaging.ServiceBus/src/Administration/SubscriptionRuntimePropertiesExtensions.cs#L65-L84) parsers assign counts only when fields exist. Verify whether a successful response missing counts is distinguishable from a reported zero.
- [Diagnostics](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Tooling.AzureServiceBus/ServiceBusInspectionDiagnostics.cs) miss busy and wrapped gateway errors from the [SDK](https://github.com/Azure/azure-sdk-for-net/blob/Azure.Messaging.ServiceBus_7.20.1/sdk/servicebus/Azure.Messaging.ServiceBus/src/Administration/HttpRequestAndResponse.cs#L100-L111). Exercise these exception shapes without exposing raw errors.
- [Peek](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/src/MiniBus.Tooling.AzureServiceBus/AzureServiceBusDeadLetterReader.cs#L30) reads only the broker correlation property and primary type header. Test header-only correlation and the processor's subject and enclosed-type fallbacks while retaining the metadata allowlist.

The standards review identified two outstanding checks, led by public entry-point coverage. The three spec checks are led by distinguishing unknown counts from real zeros.

## Original verification scope

Reviewed the package graph, runtime paths, SQL schema, storage, tooling providers and clients, developer tools, templates, sample composition, tests, CI and relevant OpenSpec requirements. Sampled implementation and tests by risk. The local probes used synthetic messages, recording doubles and disposable SQL databases. They are reproduction notes for future regression tests.

The original solution run with Podman SQL Server and Azurite had **537 passed, 10 live Azure skipped, 3 failed**. All three failures were [emulator availability checks](https://github.com/kipurane/MiniBus/blob/00cabd39064f67ad7e3790fb7c21044ec9ac4164/tests/MiniBus.AcceptanceTests/ServiceBusEmulatorBillingWorkflowTests.cs#L505) reported as `$XunitDynamicSkip$` failures with the emulator offline. The [filtered rerun](https://github.com/kipurane/MiniBus/blob/main/tests/MiniBus.AcceptanceTests/README.md#running-without-the-emulator) passed all 537 remaining local tests with the same ten live skips.

The [emulator skip fix](https://github.com/kipurane/MiniBus/blob/main/openspec/changes/fix-emulator-test-skips/tasks.md#verification) subsequently verified offline skips and rejection of skips in required integration runs.

During the original review, TypeScript and Vite built separately using installed dependencies. Release pack used `SkipClientBuild=true`. All 14 packages contained their repository READMEs. The packaged web assets matched the fresh build, and the four SQL scripts matched their source files. No live broker, running Functions host, production workload, long-duration stress test or third-party benchmark was used.
