# Scaling MiniBus on Azure

Start with the rate at which downstream consumers must finish work. A Billing queue can empty while customers wait longer for receipts. Track both the incoming queue and the oldest pending SQL outbox operation.

## Choose a hosting plan

For a new serverless deployment, start with **Flex Consumption**. Give each logical endpoint a stable name and share its durable state across all replicas.

| Plan | Scaling behavior | When to consider it |
| --- | --- | --- |
| Flex Consumption | Service Bus functions can scale independently. Optional always-ready instances reduce startup delay. | Bursts and uneven demand across queues or subscriptions. |
| Consumption (legacy) | Functions in the app scale together and can scale to zero. | Existing apps. Measure cold starts and contention between triggers before migration. |
| Premium | Keeps warm capacity and scales apps on a provisioned plan. | Predictable sustained traffic or strict startup latency targets. Compare cost at measured demand. |

On Flex, the configured maximum applies to each independently scaling group. Add always-ready capacity separately and check regional memory quota. Two functions sharing SQL can each reach their own ceiling. See Microsoft’s [hosting comparison](https://learn.microsoft.com/en-us/azure/azure-functions/functions-scale), [trigger scaling rules](https://learn.microsoft.com/en-us/azure/azure-functions/event-driven-scaling) and [Flex limits](https://learn.microsoft.com/en-us/azure/azure-functions/flex-consumption-plan#maximum-instance-count).

## Recommended production architecture

Give Billing and Inventory their own SQL state and dispatcher capacity. Both publish back to Service Bus. The Notifications consumer in this design calls an idempotent provider. All three endpoints can use Blob Storage for large payloads.

```mermaid
flowchart TD
    P[Producers] --> SB[Service Bus queues and subscriptions]
    SB --> B[Billing on Flex Consumption]
    SB --> I[Inventory on Flex Consumption]
    SB --> N[Notifications on Flex Consumption]
    B --> BS[(Billing SQL)]
    I --> ISQL[(Inventory SQL)]
    BS --> BD[Billing outbox workers]
    ISQL --> IDP[Inventory outbox workers]
    BD --> SB
    IDP --> SB
    N --> NP[Notification provider]
    B -.-> Blob[(Optional Blob Storage)]
    I -.-> Blob
    N -.-> Blob
```

> Use `InMemorySagaPersistence` only for local development and tests. Production replicas need shared durable state. Even a single instance can restart or scale to zero.

## Choose an Azure SQL Database plan

For a continuously busy MiniBus endpoint, benchmark **General Purpose with provisioned compute** first as a cost baseline. Choose the service tier for storage and availability, then choose compute for the traffic pattern. Flex Consumption can use provisioned SQL.

| Option | When to test it | What to check |
| --- | --- | --- |
| General Purpose, provisioned | Steady traffic or frequent outbox polling | Measure commit latency and sustained drain rate at peak load. |
| General Purpose, serverless | Intermittent bursts with long idle periods | Polling can prevent auto-pause. Test the first delivery after resume, connection retries and lock loss. Disable auto-pause if the delay is unacceptable. |
| Business Critical | Low storage latency or fast failover is essential | Compare p99 commit time and recovery under the same write load. |
| Hyperscale | Rapid data growth or independent storage and compute scaling | Model retained inbox, saga and outbox data after cleanup. Compare cost and peak write throughput. |

Replay the same burst at two vCore sizes. Watch CPU, data I/O, log writes and worker utilization alongside SQL pool waits and oldest eligible outbox age. Choose the smallest configuration that meets latency and drain targets with headroom. If only one saga key stalls, investigate conflicting updates before buying more compute.

See [Azure SQL service tiers](https://learn.microsoft.com/en-us/azure/azure-sql/database/service-tiers-sql-database-vcore), [serverless compute](https://learn.microsoft.com/en-us/azure/azure-sql/database/serverless-tier-overview) and [Azure SQL metrics](https://learn.microsoft.com/en-us/azure/azure-sql/database/monitoring-metrics-alerts).

## Choose concurrency

Functions runs multiple invocations per instance. MiniBus creates a dependency injection scope for each processing attempt and invokes handlers for that message in sequence. Keep mutable per-message data out of singletons. A process-local lock cannot coordinate replicas.

For a first experiment with single-message, non-session Service Bus triggers using extension 5.x, merge these settings into the app's `host.json`. These are trial values. The [Billing sample](../samples/MiniBus.Samples.Billing.FunctionApp/host.json) uses host defaults.

```json
{
  "version": "2.0",
  "concurrency": { "dynamicConcurrencyEnabled": false },
  "extensions": {
    "serviceBus": {
      "maxConcurrentCalls": 8,
      "prefetchCount": 0,
      "maxAutoLockRenewalDuration": "00:05:00"
    }
  }
}
```

1. Estimate in-flight work by multiplying active instances by effective concurrent calls per instance for each trigger. Account for core count. Five instances with eight effective calls each can have 40 messages in progress. At 200 ms per call that suggests 200 completions/s under ideal conditions. This calculation excludes startup, retries and contention.
2. Budget SQL connections and API quotas across all triggers and dispatchers. A SQL processing transaction can stay open through Blob reads and slow handlers. Begin with a scale limit the dependencies can sustain. Raise one setting at a time while watching pool waits, throttling and tail latency.
3. Start without prefetch. Prefetched messages spend lock time waiting. Check processing duration including immediate retries against lock renewal and function timeout before increasing prefetch. The renewal setting does not change the broker's initial lock duration.
4. Compare dynamic concurrency in a separate run. It overrides fixed call limits for this trigger mode. Continue watching SQL and external API limits even when the host is healthy.

See [Service Bus binding settings](https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-service-bus#hostjson-settings) and [Functions concurrency](https://learn.microsoft.com/en-us/azure/azure-functions/functions-concurrency).

### Check the reference apps before scaling

Both [Billing](../samples/MiniBus.Samples.Billing.FunctionApp/host.json) and [Inventory](../samples/MiniBus.Samples.Inventory.FunctionApp/host.json) leave Service Bus concurrency at host defaults. Save the original files and app setting overrides. Apply the trial JSON above to one app at a time, retaining Inventory logging. Record the effective calls per instance, trigger count, cores and instance cap for each run.

| Endpoint | Shipped behavior | Before adding workers |
| --- | --- | --- |
| Billing | Local runs default to in-memory payment sagas. Aspire enables SQL. | Set `BillingRequireSharedState=true`, `BillingSqlEnabled=true` and provide `BillingSql` through protected settings. Use the same database and `BillingSqlSchema=MiniBus` on all workers and the dispatcher. Other schemas require adapted migrations. For a fresh database, apply [schema scripts](../src/MiniBus.Persistence.Sql/Schema) in filename order before startup. |
| Inventory | Direct consumer with three immediate retries and no saga or outbox. | Budget downstream capacity for repeated attempts. The default `InventoryReservationLog` counts repeat deliveries and loses entries on restart. Enable [durable SQL reservations](../samples/MiniBus.Samples.Inventory.FunctionApp/README.md#durable-reservations) on every worker or reconcile effects independently by invoice ID for this one-reservation-per-invoice trial before counting useful completions. |

For an existing database, follow the [SQL upgrade precautions](../src/MiniBus.Persistence.Sql/README.md#setup). Stop all processors, writers and dispatchers and take a backup before applying migrations. Script 006 rebuilds the inbox primary key and unique saga index. Allow downtime and transaction log space, then run startup validation and `minibus doctor` before resuming traffic.

Both Billing and its timer dispatcher require explicit SQL configuration whenever `WEBSITE_SITE_NAME` is nonblank, even if the flag is false. Set `BillingRequireSharedState` to true or false on hosts without this marker. Use true for shared deployments. Empty or malformed values stop registration. Registration cannot detect replica counts or prove workers share a database.

The sample schedules `InvoicePaymentTimeout` but ships without a trigger for `billing-timeouts`. Before testing cross-worker resumption, deploy a trigger that passes those messages to the Billing processor. Verify that a second worker resumes the saga for the same invoice ID. Keep the SQL dispatcher running during concurrency rollback.

For each endpoint, record a baseline and repeat the same steady, burst and dependency outage loads at each step. Set latency and recovery deadlines before the run. Use the [hosted benchmark](hosted-delivery.md) for matched transport measurements and repeat with the sample handlers and timer to cover their work.

- **Scale limit.** Reserve capacity for other clients and dispatchers. Divide remaining concurrent dependency slots by measured peak slots per instance and round down. Use the smallest result across dependencies and allocate it across competing triggers. If even one instance exceeds the budget, lower concurrency first. Check sustained arrival rate against useful completions and outbox drain.
- **SQL lease.** Start with the five-minute claim lease and 100-row batch. Measure from claim through the final status write under retries and pauses. Keep the worst observed duration plus a declared safety margin below the lease. Reduce batch size or adjust the lease and retest crash recovery since longer leases delay reclaim.
- **Rollback.** Restore the previous cap and host settings if tail latency exceeds the target, locks are lost, throttling persists or backlog misses its drain deadline. On Billing also roll back dispatcher tuning for lost claims or growing eligible age. Confirm drain and reconcile persisted effects. On Inventory reconcile unique reservations against submitted invoice IDs after retries.

These trials establish a deployment-specific limit only after measurements. No hosted production ceiling has been verified here.

### Batch receiving

Keep single-message triggers as the default. Grouping independent receives can save broker calls, but every locked message waits for the attempts and settlements ahead of it. The [emulator comparison](../tests/MiniBus.AcceptanceTests/BatchReceiveScenario.cs) exercises the SDK receiver and calls `MiniBusProcessor.ProcessAsync` once per delivery. It does not enable a Functions batch trigger.

For a sequential receiver without renewal, use the shortest remaining lock at receipt. Subtract a safety margin for clock skew, scheduling and network stalls. Divide what remains by a conservative per-message time including all immediate attempts, disposal and settlement, rounding down. For example, 20 seconds left with 5 seconds reserved and 6 seconds per message allows at most two. If even one cannot fit, address lock duration or processing time first. Test with slow dependencies and roll back to singles on lock loss or increased redelivery.

The local queue had a 60-second lock. Each pass preloaded 12 commands with a 20 ms delay per handler attempt. Six succeeded immediately, three recovered on the only immediate retry and three exhausted retries. Each pass verified 18 distinct disposed handler instances, nine individual completions and three matching dead letters. No prefetch, renewal, sessions or SQL were involved.

One local run after a single-receive warm-up gave the following results. Grouping saved nine receive calls and left about 129 ms less lock headroom. An 11.8 ms difference in elapsed time from one pair of runs is too little evidence to recommend batching.

| Receive limit | Actual groups | Elapsed | Minimum remaining lock |
| --- | --- | --- | --- |
| 1 | 12 × 1 | 566.7 ms | 59,938.0 ms |
| 4 | 3 × 4 | 554.9 ms | 59,809.4 ms |

[Run the comparison](../tests/MiniBus.AcceptanceTests/README.md#compare-single-and-grouped-receives) against a fresh emulator.

Elapsed time covers the receive loop through the final settlement, including test assertions. Remaining lock uses broker expiry minus local UTC after processing returns. These observations exclude seeding and DLQ inspection. Repeat under hosted load before sizing a deployment.

## Protect shared state

Enable [SQL persistence](../src/MiniBus.Persistence.Sql/README.md) with the inbox and outbox for durable workflows. Apply the schema scripts in order and point every replica of an endpoint at the same database and schema. The [Billing configuration](../samples/MiniBus.Samples.Billing.FunctionApp/MiniBusFunctionAppConfiguration.cs) falls back to in-memory sagas without SQL. A timeout seven days later may reach another process, even with a one-instance limit.

### Same message delivered twice

[Service Bus locks](https://learn.microsoft.com/en-us/azure/service-bus-messaging/message-transfers-locks-settlement) normally keep competing workers off the same delivery. Lock loss or failed settlement can cause redelivery. With the SQL inbox enabled, the endpoint name and logical message ID identify the reservation.

```mermaid
sequenceDiagram
    participant A as Worker A
    participant DB as Shared SQL
    participant B as Worker B
    A->>DB: Reserve message 123
    B->>DB: Reserve message 123 and wait
    alt A commits
        A->>DB: Commit inbox, enlisted changes and outbox
        DB-->>B: Duplicate, skip business work
    else A rolls back
        A->>DB: Release reservation
        DB-->>B: Reservation acquired, run handler
    end
```

Keep IDs stable on retries and retain inbox records through the replay window. Enlist business writes in the [handler transaction](../src/MiniBus.Persistence.Sql/README.md#handler-sql-commands). Use idempotency keys for external calls. A dispatcher can send again after losing an acknowledgement. Without an inbox, handlers must handle redelivery themselves.

### Different messages for the same saga

Payment and inventory messages can both load order 123 at version 1. When payment commits version 2, the stale inventory save fails the SQL rowversion check. MiniBus routes the failure through recoverability. A retry can reload version 2. Bound retries and monitor conflicts and dead letters. More workers can increase contention on a hot order.

### Service Bus sessions

Use [Service Bus sessions](https://learn.microsoft.com/en-us/azure/service-bus-messaging/message-sessions) for exclusive processing per order within one queue or subscription. Set the same opaque business key on every producer operation in the flow. Give each message its own ID.

```csharp
var headers = new Dictionary<string, string>
{
    [MiniBus.Core.Headers.MiniBusHeaderNames.SessionId] = orderKey
};
await dispatcher.SendAsync(command, headers, cancellationToken);
await dispatcher.PublishAsync(orderCreated, headers, cancellationToken);
```

Use a nonblank key of [at most 128 characters](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-quotas). MiniBus rejects invalid keys before writing a claim-check payload. Invalid broker keys on new deliveries use permanent failure policy before handlers run. Committed duplicates still skip processing. MiniBus maps `MiniBus.SessionId` to the broker property. On receive the broker value wins, even when absent. Correlation alone never creates a session. Handler sends, publishes and saga timeouts inherit the key through normal header propagation. Adding this header to `SensitiveHeaders` suppresses propagation to new operations. Use a nonsecret key because application properties, SQL outbox rows and diagnostic headers can expose it. Stored replay reuses the saved key. Delayed retries copy the original broker session.

1. Provision new queues and topic **subscriptions** with `RequiresSession = true`, including dedicated retry and timeout queues. Route only keyed traffic to these entities. A missing key can dead-letter a message. The Billing emulator config includes `session-test-queue`. Recreate an old emulator or use isolated verification to load it.
2. Enable sessions on each corresponding listener. For a manual function, keep the same message, actions and cancellation token parameters and delegate to `MiniBusProcessor.ProcessAsync`.

   ```csharp
   [ServiceBusTrigger("orders", Connection = "Bus", IsSessionsEnabled = true, AutoCompleteMessages = false)]
   ```

   For generated functions use the named property on the declaration.

   ```csharp
   [assembly: MiniBusSourceGeneratedServiceBusQueueFunction("Commands", "orders", "Bus", IsSessionsEnabled = true)]
   [assembly: MiniBusSourceGeneratedServiceBusTopicFunction("Events", "events", "orders", "Bus", IsSessionsEnabled = true)]
   ```

3. Before changing dispatcher routes, stop old producers and drain or isolate all unkeyed SQL outbox rows under their original mappings. Include pending, claimed, retrying and quarantined work. Check scheduled deliveries and old consumers that can still produce unkeyed work. Replay resolves the current destination from the stored type. Keep a separate dispatcher and endpoint for legacy work if it cannot drain before cutover.
4. Call `routes.RequireSession("orders")` for every required destination in producers, handlers and outbox workers. Include retry and timeout routes. For topics this guard applies to every publication to the topic. It rejects missing keys before transport dispatch so legacy rows stay subject to outbox retry and quarantine. Resolve any stranded rows through the original mappings. Leave mixed topics unguarded only if filters exclude unkeyed traffic from session subscriptions.
5. For startup validation call `endpoint.IncludeTriggersFromAssemblyOf<OrdersFunction>()` with a marker type from the function app, then declare `endpoint.Queue<CreateOrder>("orders", requiresSession: true)`. Use the same flag for `Subscription`, `RetryQueue` and timeout queues. Explicit `true` and `false` both require registered listener evidence. Omitted mode assumes an ordinary listener when checking triggers. Match these declarations in the [doctor manifest](../src/MiniBus.Tooling.Cli/README.md#deployment-doctor).
6. Start listeners before switching producers. Keep old routes available for rollback. Budget [maxConcurrentSessions](https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-service-bus) against SQL and downstream capacity. Process one delivery at a time per session and size lock renewal for the slowest handler.

Other sessions can run concurrently. Parallel dispatch, separate entities, retry scheduling and dead-letter replay can change arrival order. A lost session lock permits another owner while work may still be running. Completion failure propagates even after SQL commit. Keep inbox deduplication and idempotent effects, and handle [early events](../src/MiniBus.AzureFunctions/README.md#events-that-arrive-before-the-saga-starts). [Dead-letter recovery](../src/MiniBus.Tooling.AzureServiceBus/README.md) preserves the broker key and inbox identity. Session-required targets reject recovery without a valid broker key. Replay cannot restore the original position.

## Size the outbox dispatcher

In this example two Billing instances compete for work. Inventory can scale separately and owns its own state.

```mermaid
flowchart LR
    Q[Service Bus invoice queue] --> A[Billing instance A]
    Q --> B[Billing instance B]
    A --> DB[(Billing SQL inbox, sagas and outbox)]
    B --> DB
    DB --> D[Billing dispatcher]
    D --> R[Receipt queue]
    D --> E[InvoiceCreated topic]
    D --> I[Inventory queue]
    I --> F[Inventory instances]
    F --> S[(Inventory SQL)]
```

The [Billing handler](../samples/MiniBus.Samples.Billing.FunctionApp/Handlers/CreateInvoiceHandler.cs) emits three operations per invoice. Count later saga timeouts and retries separately. The [sample timer](../samples/MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp/BillingOutboxDispatcherFunction.cs) drains bounded batches. [Azure runs a single invocation of a given timer at a time](https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-timer#scale-out), even as incoming workers scale out.

| Example using local settings | Calculation |
| --- | --- |
| Incoming demand | 20 invoices/s × 3 operations = 60 rows/s |
| Scheduled capacity | 5 batches × 100 rows every 15 seconds ≈ 33 rows/s |
| Growth with full batches and on-time ticks | 900 arrivals − 500 sends = 400 pending rows every 15 seconds |

This is a sizing example. The [dispatcher](../src/MiniBus.Persistence.Sql/SqlMiniBusOutboxDispatcher.cs) awaits each send and status update in sequence by default. Slow sends, retries and missed ticks can lower capacity further. Measure a full batch under load and allow lease headroom through the last status update. An expired claim can be reclaimed while the original worker is still sending.

[Compare queue arrivals and completions with dispatcher and host pressure](monitoring/README.md#detect-downstream-saturation) before increasing concurrency.

If eligible work keeps aging, check failures and [dispatcher health](../README.md#operational-tooling) first. Adjust cadence or batches within the invocation and lease budgets. For sustained demand, evaluate independent workers sharing SQL claims. Verify replay safety and SQL headroom before adding workers. For independent messages, try `options.DispatcherMaxConcurrency = 4;` in SQL configuration. This limits concurrent send and status work per batch. It cannot raise the 500-row tick ceiling. Check ordering, thread safety and pool capacity across all workers. Return to one if throttling, pool waits or claim losses increase.

### Local comparison

[Three warm runs](../openspec/changes/scale-sql-outbox-dispatch/comparison.md) per strategy used SQL Server 2022 under Podman and a simulated 10 ms broker delay. Times cover claim through status for 100 ready sends. Actual Service Bus costs and hosted capacity remain unmeasured.

| Strategy | Elapsed ms | Median ms |
| --- | --- | --- |
| Sequential | 1407, 1311, 1414 | 1407 |
| Four slots in one claim | 340, 337, 338 | 338 |
| Simulated groups of ten with individual SQL writes | 195, 210, 210 | 210 |
| Sequential sends with one SQL update per ten successes | 1239, 1192, 1277 | 1239 |
| Four sequential workers claiming up to 25 each, up to four batches each | 706, 692, 664 | 692 |

Grouping assumes compatible destinations, sizes and schedules. A lost acknowledgement could replay the entire group. Deferred SQL updates also leave more accepted sends outstanding on a crash. Bounded concurrency retains individual transport calls and guarded updates. Competing claim owners can take partial batches. In an initial single pass they claimed only 52 rows in total.

With four slots, the Billing timer’s bounded drain method took 1.778, 1.465 and 1.050 seconds on successive calls. Seeding 600, then 300 and 300 rows left 100, zero and zero pending. Even the longest whole drain used under two seconds of the 15-second interval, bounding each batch well inside its five-minute lease. This models arrivals between calls and excludes host scheduling delays. Repeat with real payloads, transport retries and outages before sizing a deployment.

## Handle large payloads

Use [Blob claim-check](../src/MiniBus.AzureFunctions/README.md#azure-storage-payload-persistence-and-claim-check) to keep large bodies off the broker. Configure the payload store and enable resolution on receiving endpoints. Set retention beyond scheduling, retries and outbox replay.

```mermaid
flowchart LR
    P[Producer] -->|Upload body| B[(Blob Storage)]
    P -->|Send reference| Q[Service Bus]
    Q --> F[Function]
    F -->|Read body| B
    F -->|Deserialize| H[Handler]
```

The consumer still buffers the payload. Sixteen simultaneous 20 MiB bodies require 320 MiB for body bytes alone. Measure peak memory including deserialization. Reduce concurrency or partition large inputs into independently retryable messages when memory is tight.

### Streaming payload experiment

Keep the buffered claim-check contract for now. A local streaming prototype reduced the median sampled peak working set by 91 MiB (22%) across three runs per mode. It still materializes every string. Profile representative contracts on the target host before introducing a stream-aware serializer and defining how retries reopen data.

Run from the repository root with Azurite Blob listening on localhost port 10000 under the default development account. Each process creates a unique container, deletes it in a finally block and checks that it is gone.

```sh
dotnet build eng/PayloadBenchmark -c Release
for mode in buffered streaming streaming buffered buffered streaming; do
  dotnet eng/PayloadBenchmark/bin/Release/net10.0/PayloadBenchmark.dll "$mode" || exit 1
done
```

On macOS arm64 with SDK 10.0.405, each process warmed up once, collected garbage and ran ten waves of four concurrent reads of one 8,388,609-byte JSON array. All 40 reads per process matched the 65,536 original strings. Values below follow run order within each mode.

| Reader | Baseline MiB | Sampled peak MiB | p50 ms | p95 ms |
| --- | --- | --- | --- | --- |
| Buffered | 157 / 157 / 161 | 413 / 411 / 427 | 99 / 100 / 103 | 117 / 118 / 130 |
| Streaming | 153 / 153 / 153 | 322 / 291 / 325 | 93 / 98 / 94 | 110 / 107 / 112 |

Timing covers reference validation, Blob I/O and JSON decoding. The baseline uses `IMiniBusClaimCheckPayloadStore.ReadAsync` and the Core JSON serializer. The prototype uses `OpenReadAsync` and asynchronous JSON decoding with the same Web defaults. Process working set sampled every 5 ms includes SDK buffers, expected values and GC effects and can miss brief peaks. These local results exclude uploads, broker delivery and handler work. Repeat on Azure before estimating production capacity.

Cached Blob bytes can still be returned after cancellation. Check cancellation before handing off decoded data, dispose the stream on every exit and open a fresh stream from the original reference for each retry. Reading and disposing leave expiry metadata intact. Keep the Blob available throughout the replay window and manage deletion separately.

## Test a deployment

Start with the [local delivery benchmark](delivery-benchmark.md). It exercises transport and persistence in process. Use the [cross-process recovery check](delivery-benchmark.md#cross-process-recovery) to exercise overlapping workers and crash recovery on local services. Run the [Functions delivery benchmark](hosted-delivery.md) on an isolated deployment with a cost limit and a cleanup plan. The following is a proposed test plan. No Azure throughput figures are claimed here.

| Exercise | Evidence to collect |
| --- | --- |
| Cold start, steady load and bursts across distinct keys | Record plan, active instances, concurrency, useful completions/s, p50/p95/p99 from enqueue through downstream settlement, cost and time to drain. |
| Same IDs on overlapping workers, interruption around commit and send | Reconcile logical IDs with committed effects, duplicate skips, outbox replay and final settlements. Confirm distinct worker IDs overlapped. |
| Concurrent saga starts and updates on one key versus many | Check final state, conflicts, retries, missing events and dead letters. |
| Multiple dispatchers, expired claims, SQL outage and broker throttling | Track oldest eligible age, lock loss, pool waits, retry rates and recovery after restoring dependencies. |
| Large inline and Blob-backed messages | Compare peak memory, transaction duration, Blob latency and failures. |

Stop increasing load when backlog grows under steady traffic, dependency errors rise or latency exceeds the application's target. Return to the last stable settings and confirm the backlog drains. Reconcile business outcomes before deleting test resources. Record hosted results separately from local runs.
