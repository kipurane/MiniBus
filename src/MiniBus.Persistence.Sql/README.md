# MiniBus.Persistence.Sql

`MiniBus.Persistence.Sql` provides SQL Server and Azure SQL persistence for MiniBus inbox, outbox, outbox dispatch, cleanup, and saga state.

See [Size the outbox dispatcher](https://github.com/kipurane/MiniBus/blob/main/docs/scaling-on-azure.md#size-the-outbox-dispatcher) for batch limits, timer cadence and lease sizing.

It includes:

- SQL inbox duplicate detection by endpoint and logical message id.
- SQL outbox capture for outgoing `Send`, `Publish`, and `Schedule` operations.
- `SqlMiniBusOutboxDispatcher` for dispatching pending outbox operations.
- Optional hosted-service SQL outbox dispatch for single-process hosts.
- Stable outgoing message IDs across dispatch retries.
- Claim lease recovery and failure metadata for outbox retry.
- Optional [dispatcher health sampling, alert rules and Grafana dashboards](https://github.com/kipurane/MiniBus/tree/main/docs/monitoring).
- Cleanup APIs for expired inbox and outbox rows.
- SQL-backed `ISagaPersistence` with optimistic concurrency.
- Explicit SQL schema scripts packaged under `contentFiles/any/any/Schema/`.

## Setup

NuGet restores the scripts with build action `None`. Apply every script from the package or the matching `src/MiniBus.Persistence.Sql/Schema/` directory to the target database in filename order before enabling the package.

```text
001-inbox-outbox.sql
002-outbox-outgoing-message-id.sql
003-sagas.sql
004-outbox-correlation-id.sql
005-outbox-retries.sql
006-exact-keys.sql
007-producer-keys.sql
```

MiniBus ships explicit scripts instead of applying migrations at runtime. The scripts target the default `MiniBus` schema and table names. If an application configures custom SQL schema or table names, adapt the scripts through the application's normal database deployment process.

Stop all processors, writers and dispatchers before upgrading. Back up the database. Script 005 adds two nullable timestamps and preserves existing rows and attempt counts. Apply it before starting the new dispatchers. Use consistent retry settings across workers. Older dispatchers ignore both timestamps, so reconcile deferred and quarantined operations before rolling back.

Script 006 rebuilds the inbox primary key and the unique saga index in a transaction. Allow downtime and transaction log space for both tables. Review custom constraints, dependent foreign keys and renamed indexes before running it. Apply all scripts in order, then run startup validation and `minibus doctor` before restarting traffic. Use the indexed computed column SET options shown in 006 for all writers. Keep the existing SQL Server limit of 1,700 bytes for the combined saga index key in mind.

To roll back before traffic resumes, restore the backup with the previous binaries. After new writes, reconcile distinct keys that the old collation would merge before any downgrade. Migration cannot reconstruct deliveries previously skipped as duplicates.

Configured SQL schema and table names are treated as identifiers, not SQL fragments. Runtime SQL commands bracket-quote each configured schema/table identifier and escape closing brackets before interpolation. Empty, whitespace-only, and control-character identifiers are rejected.

Register SQL persistence with a SQL Server or Azure SQL connection string:

```csharp
services.AddMiniBusSqlPersistence(
    connectionString,
    options =>
    {
        options.DispatcherBatchSize = 100;
        options.OutboxClaimLeaseDuration = TimeSpan.FromMinutes(5);
        options.OutboxInitialRetryDelay = TimeSpan.FromSeconds(30);
        options.OutboxMaxAttempts = 10;
        options.SagaTableName = "Sagas";
    });
```

Use the factory overload when the application owns connection creation:

```csharp
services.AddMiniBusSqlPersistence(options =>
{
    options.ConnectionFactory = () => CreateSqlConnection();
    options.DispatcherBatchSize = 100;
});
```

## Inbox and outbox behavior

With the default SQL settings, MiniBus reserves the endpoint and logical ID before resolving the body or invoking handlers. A duplicate skips handlers and sagas. Successful processing commits the inbox record, captured outgoing operations and saga changes together before the Azure Functions adapter completes the received message. A rollback undoes these SQL writes. If the commit outcome is unknown, the processor propagates the failure and the inbox can resolve a redelivery.

In outbox mode, each awaited handler call to `Send`, `Publish` or `Schedule` captures the serialized payload before returning. Later changes to the object or nested collections cannot alter earlier operations. Serialization errors can surface during that call. Claim-check storage and SQL inserts still happen during commit. Custom persistence sessions can implement `IMiniBusPersistenceSession.Capture` to snapshot operations. The default retains the original operation.

Set the switches on `options.Persistence` in `AddMiniBusAzureFunctions`. Setting only `EnableOutbox = false` keeps inbox reservation and transactional saga changes. Sends, publishes and schedules go directly to the transport and can repeat after rollback. Setting both switches to `false` skips the processing session entirely. Each delivery runs again, neither inbox nor outbox is written and any SQL saga persistence runs independently. Outbox-only configuration is rejected because repeated incoming messages can produce identical outgoing IDs.

### Identity constraints

Migration 006 indexes the UTF-16 bytes of endpoint and logical message ID for the inbox, and of data type and correlation ID for sagas. Case, accents and trailing spaces matter regardless of database collation. For example, `Order-ABC`, `order-abc` and `Order-ABC ` are three deliveries. Reuse the exact original spelling for retries and saga lookups. [Scoped dispatch](#sharing-an-outbox-across-endpoints) also matches endpoint names exactly. Keep endpoint names, inbox IDs and saga correlation IDs within 200 UTF-16 code units each.

Handler outbox IDs use endpoint, logical ID, sequence, operation kind and stored message type. Pipe-free fields retain the previous ID. If any field contains `|`, the writer encodes the fields as a JSON array and prefixes the digest with `v2-`. For example, `Billing` with ID `EU|123` and `Billing|EU` with ID `123` now produce distinct IDs. Unkeyed producer calls generate fresh IDs. [Keyed retries](#producer-idempotency) reuse the original ID.

Pending rows keep their stored IDs through upgrade and replay. Reprocessing an old pipe-containing input after deleting or expiring its inbox entry can generate a different outgoing ID. Retain the inbox through the retry window and reconcile previous sends and business effects before reprocessing. Broker duplicate detection cannot match two different IDs.

## HTTP requests and workers

Register an `IMessageSerializer` and call `AddMiniBusSqlPersistence` as above. Inject `SqlMiniBusOutboxWriter` into the application. Use the same database and schema as the dispatcher. The writer takes the connection from your transaction and creates no inbox record.

```csharp
await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
await SaveOrderAsync(connection, transaction, order, cancellationToken);

var operation = new MiniBusOutboxOperation(
    MiniBusOutboxOperationKind.Publish,
    new OrderPlaced(order.Id),
    typeof(OrderPlaced),
    new Dictionary<string, string> { [MiniBusHeaderNames.CorrelationId] = order.Id.ToString() },
    DueTime: null);

var outgoingId = await writer.EnqueueAsync(transaction, "OrdersApi", operation, cancellationToken);
await transaction.CommitAsync(cancellationToken);
```

Start with an open connection. Await each enqueue before the next. Use `Send` for commands or `Schedule` with a due time for scheduled delivery. Supply the original message instance. Both writer methods reject captured handler snapshots because their frozen headers would override the new outgoing ID. Supply fresh headers without retry, exception or claim-check metadata. The configured serializer handles message identities and claim-check. Roll back or dispose the uncommitted transaction on failure. Blob writes can survive SQL rollback.

Run a polling dispatcher that includes the producing endpoint. The writer never wakes the dispatcher or sends directly. Each unkeyed call generates a new `producer:<guid>` ID, also stored in `IncomingMessageId` as a source marker for tooling. Unkeyed writes do not require script 007.

A timeout after broker acceptance can cause another delivery with the same outgoing ID. Make consumers idempotent. With `EnqueueAsync`, a repeated HTTP request or worker execution creates a fresh ID. Protect the business write with an application idempotency key and check that key before repeating a transaction whose commit outcome is unknown.

### Producer idempotency

For [effectively-once business processing](../../README.md#designing-for-duplicate-delivery), decide which requests represent the same operation. For example, assign a payment ID before the first request and reuse it across retries. A second installment needs its own payment ID.

Apply `007-producer-keys.sql` in the outbox schema. Grant the writer SELECT, INSERT and DELETE on `ProducerKeys`. To retry the order example above, construct the operation first and use this transaction in place of the unkeyed one.

```csharp
var key = new SqlProducerKey("place-order", order.Id.ToString(), TimeSpan.FromDays(7));
await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
var result = await writer.EnqueueOnceAsync(transaction, "OrdersApi", operation, key, cancellationToken);
if (!result.IsDuplicate)
{
    await SaveOrderAsync(connection, transaction, order, cancellationToken);
}
await transaction.CommitAsync(cancellationToken);
return result.OutgoingMessageId;
```

Retry an uncertain commit on a new transaction with the same outbox table, endpoint, operation name and key. The writer resolves the schema and table names through the SQL catalog on each keyed call. Alternate spellings that SQL resolves to the same table share a key. Keep the table and schema names unchanged during the retry window. For endpoint, operation and key, use well-formed Unicode and stable spelling including case, accents and spaces. Include tenant identity where necessary. A matching request returns the original ID even after outbox cleanup. A change to serialized bytes, effective headers (including contract and correlation), kind or scheduled instant throws `InvalidOperationException`. Header order and the replaced message ID are ignored. Use stable serialization across deployments. Roll back on failure. Competing transactions may wait, so keep transactions short and retry deadlocks from the beginning.

Choose a lifetime covering the full retry window plus transaction time. SQL starts it at insertion, rounded up to whole seconds (1 through 2,147,483,647). Retries do not extend it. After expiry the same key can create a fresh operation even if the old row remains pending. For unused expired keys, periodically run `DELETE TOP (1000) FROM MiniBus.ProducerKeys WHERE ExpiresUtc <= SYSUTCDATETIME()` in the appropriate schema until caught up.

Keep a unique business constraint such as `(TenantId, PaymentId)` for longer-lived guarantees and validate details outside the message. Protect provider calls separately. Test concurrent submissions and a lost commit response, then redeliver the command and verify one charge at the provider.

## Handler SQL commands

`AddMiniBusSqlPersistence` registers `ISqlMiniBusCommandFactory` in the processing attempt scope. Inject it into a scoped or transient handler or repository. With the inbox enabled, each command uses the same open connection and transaction as the inbox reservation, saga work and any captured outbox operations.

```csharp
public sealed class InvoiceWriter(ISqlMiniBusCommandFactory commands)
    : IHandleMessages<InvoiceCreated>
{
    public async Task Handle(InvoiceCreated message, MiniBusContext context, CancellationToken cancellationToken)
    {
        await using var command = commands.CreateCommand();
        command.CommandText = "INSERT INTO dbo.Invoices (Id) VALUES (@Id)";
        var id = command.CreateParameter();
        id.ParameterName = "@Id";
        id.Value = message.InvoiceId;
        command.Parameters.Add(id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
```

The application supplies the table. Create commands inside `Handle`, run them sequentially and dispose them before returning. Leave the connection and transaction open and unchanged. Let failures propagate so the owner can roll back. A retry gets a fresh scope and committed duplicates skip the handler. Calling `CreateCommand()` outside active SQL processing or with the inbox disabled throws `InvalidOperationException`.

Independently opened business transactions and external side effects are outside this transaction. `SqlMiniBusPersistenceSessionFactory.CreateForTransaction` lets a caller explicitly manage a session on its own open connection and transaction. The caller owns commit, rollback and disposal. A handler's own connection does not automatically join the Functions processor session.

The switches control the processor. A direct call to a SQL session's `CommitAsync` still writes an inbox record and the supplied operations. Call `TryBeginAsync` before business work. If it returns `false`, skip both the work and the session's `CommitAsync`. When supplying a caller-owned session to the processor, use processing without settlement and complete the broker message only after the outer transaction commits.

`SqlOutboxOperationSerializer.SerializeAsync` and the transport's asynchronous message factory share outgoing message preparation. With claim-check enabled, use `SerializeAsync` for fresh outbox operations. The selected identity is stored consistently in the message-type column and prepared headers, and replay preserves historical identity headers.

Outgoing operations are at-least-once. The SQL outbox dispatcher claims a bounded batch, dispatches each operation through the configured transport, and marks successful rows dispatched. If a process exits after the broker accepts a message but before the row is marked dispatched, the operation can be sent again. Use deterministic outgoing message ids, broker duplicate detection where configured, and idempotent receivers.

Outbox dispatch is separate from handler and saga execution. Handlers and sagas finish by committing inbox, outbox, and saga state durably; transport dispatch happens later through either an application-owned manual drain or the optional hosted drain. That separation is what lets the SQL outbox recover after process crashes without holding broker calls inside the SQL transaction.

The dispatching host must supply an `IMessageSerializer`, the contract identity mappings, and an `IMiniBusOutboxDispatcher`. For Azure Service Bus, map the interface to the configured transport instance.

```csharp
services.AddSingleton<IMiniBusOutboxDispatcher>(provider =>
    provider.GetRequiredService<AzureServiceBusTransportDispatcher>());
```

Set `options.DispatcherMaxConcurrency = 4;` in SQL persistence configuration to let up to four independent operations overlap within each claimed batch. The default is one. Nonpositive limits fail before claiming. Each slot covers transport and its SQL status update. Manual, timer and hosted drains use the same setting. Separate invocations and workers each have their own budget.

Values above one can reorder delivery. Use thread-safe senders and stores, and return a fresh connection from each factory call. Check pool waits and broker throttling before increasing the limit. A failed operation does not cancel its siblings. If recording failure throws, the parallel loop stops taking work and waits for started rows. Host cancellation reaches in-flight operations. Unfinished claims can replay after lease expiry with their original IDs and schedules.

Manual dispatch remains the default. A timer or worker can drain one batch per call.

```csharp
var dispatcher = serviceProvider.GetRequiredService<SqlMiniBusOutboxDispatcher>();
var dispatched = await dispatcher.DispatchPendingAsync(cancellationToken);
```

`DispatchPendingAsync(CancellationToken)` claims and dispatches one SQL batch. Dispatcher workers that want a bounded drain can use the named multi-batch API:

```csharp
var dispatched = await dispatcher.DispatchPendingBatchesAsync(maxBatches: 10, cancellationToken);
```

Azure Functions timer triggers should keep the function body thin. Resolve `SqlMiniBusOutboxDispatcher` from dependency injection, choose an application-owned bounded drain size, and call the existing dispatcher API:

```csharp
public sealed class OutboxDispatcherFunction
{
    private readonly SqlMiniBusOutboxDispatcher _dispatcher;

    public OutboxDispatcherFunction(SqlMiniBusOutboxDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    [Function("OutboxDispatcher")]
    public Task Run(
        [TimerTrigger("%OutboxDispatchSchedule%")] TimerInfo timer,
        CancellationToken cancellationToken)
    {
        return _dispatcher.DispatchPendingBatchesAsync(maxBatches: 5, cancellationToken);
    }
}
```

The application sets the timer schedule and drain bound. Short intervals lower latency but increase idle SQL polling. Larger `maxBatches` values can drain bursts faster but keep one timer invocation active longer. Check the operating limits below before scaling out.

### Choosing an outbox dispatch host

All dispatch hosting models use the same durable primitive: `SqlMiniBusOutboxDispatcher` claims committed SQL rows, dispatches through the configured transport, and records success or failure metadata. Choose the host based on operational ownership and latency needs:

| Dispatch host | Wake-up behavior | Recommended use |
| --- | --- | --- |
| Manual command or maintenance job | Runs only when invoked | Tests, local troubleshooting, scripted drains, custom schedulers |
| Same process hosted service | Best-effort in-process wake-up after successful MiniBus-owned commits, plus polling | Single-process hosts that intentionally want low-latency automatic draining in the processing host |
| Timer-triggered Azure Function in the processing Function App | Timer cadence | Small Azure Functions deployments that want one host boundary and explicit trigger scheduling |
| Separate timer-triggered dispatcher Function App | Timer cadence | Production-style Azure Functions deployments where processing and outbox draining should be deployed, scaled, observed, and restarted independently |
| Separate worker or hosted service process | Poll interval unless the app adds its own signal | Dedicated dispatcher ownership outside Azure Functions |

The same-process hosted service can feel nearly instant because MiniBus wakes the local dispatcher after the SQL transaction commits. That wake-up is a process-local hint, not part of the SQL transaction and not a correctness mechanism. A separate dispatcher app does not receive that built-in in-memory wake-up from the handler app; it discovers committed rows through its timer or polling cadence. Both shapes remain correct because SQL claims and claim-lease recovery coordinate the real work.

Avoid running multiple scheduler types for the same outbox unless that is a deliberate scale-out or recovery choice. Multiple dispatchers can coexist because SQL claims coordinate rows, but outgoing delivery remains at-least-once after crash windows.

### Sharing an outbox across endpoints

By default, the built-in SQL store claims rows from any endpoint. Each unscoped dispatcher must resolve and route every stored message type, including older identities. If Billing and Inventory have different routes, configure each dispatcher with the exact producing endpoint name stored in `Outbox.EndpointName`. For example, the worker draining Billing rows uses

```csharp
services.AddMiniBusSqlPersistence(connectionString,
    options => options.DispatcherEndpointName = "Billing");
```

Set the Inventory worker to `"Inventory"`. The name identifies the producer, even when the outgoing destination is another endpoint. Matching includes case and trailing spaces. Blank names and names longer than 200 UTF-16 code units are rejected.

Stop incompatible unscoped workers before switching. Check pending rows for historical endpoint names and keep a capable dispatcher for each until drained. Setting the option back to `null` restores table-wide claims. No schema change is needed. The filter applies to new claims, due retries and expired leases across all dispatch hosts. Writes and retention cleanup remain unchanged.

### Hosted dispatch

Single-process hosts can opt into automatic hosted dispatch after SQL persistence registration:

```csharp
services
    .AddMiniBusSqlPersistence(connectionString)
    .AddMiniBusSqlHostedOutboxDispatch(options =>
    {
        options.PollInterval = TimeSpan.FromSeconds(5);
        options.MaxBatchesPerCycle = 10;
        options.FailureBackoff = TimeSpan.FromSeconds(30);
        options.DrainOnStartup = true;
    });
```

Hosted dispatch validates that `PollInterval`, `MaxBatchesPerCycle`, and `FailureBackoff` are greater than zero. `DrainOnStartup` controls whether the background service runs an immediate drain cycle before waiting for the first poll interval. The mutable options object is used only during registration; the hosted dispatcher receives an immutable settings snapshot. After successful MiniBus-owned SQL commits with outbox work, the hosted service receives a best-effort in-process wake-up; correctness still depends on polling and SQL claim-lease recovery, so application-owned transactions continue to be discovered through polling.

Advanced hosts can replace `ISqlMiniBusOutboxDispatchSignal` before calling `AddMiniBusSqlHostedOutboxDispatch` when they need custom in-process wake-up coordination. Custom signal implementations must treat `Wake` as best-effort and propagate cancellation from `WaitAsync`.

## Claim ownership

Lease expiry lets another worker reclaim an operation. Until that happens the current worker can still finish. Each claim increments `AttemptCount` atomically. SQL accepts a status update only when the row still holds that attempt's claim. A late success, transport error or decode error cannot overwrite a newer claim or change its retry policy.

If you call `ISqlMiniBusOutboxStore` directly, pass the `Id` and `AttemptCount` returned together by `ClaimPendingAsync` to `TryMarkDispatchedAsync(id, attemptCount, cancellationToken)` or `TryMarkFailedAsync(id, attemptCount, exception, cancellationToken)`. Both return `false` when the claim is gone. Stop processing that result. Never look up a newer attempt number to retry the write. Custom stores must check ownership and update state atomically.

Stop old workers before deploying this change. Older versions can still write by ID alone. Apply all scripts through 007 for the current package. Preserve the attempt count during manual recovery.

The dispatcher counts only confirmed updates as successful. A rejected transport result counts once toward the failed batch total and sets `minibus.sql_outbox.dispatch_outcome` to `claim_lost` on the individual operation count and duration. Check the batch duration and lease settings if this happens repeatedly. The broker may already have accepted the send.

## Retries and quarantine

When the current owner fails to decode or send an operation, SQL records the error, releases the claim and sets `NextAttemptUtc` below the attempt limit. The first delay defaults to 30 seconds. It doubles after each subsequent failed attempt up to 64 times the initial delay (32 minutes by default). Set a positive initial delay of at most 33,554,431 seconds. MiniBus rounds fractional seconds up.

The next claim skips deferred rows and orders eligible operations by retry time or original creation time. This gives waiting work a turn even when a whole batch fails and the next poll comes after the retry time. The broker schedule in `DueTime` stays unchanged. A failed batch still ends a bounded drain and an entirely undecodable batch still throws. Continue polling after failures. Hosted `FailureBackoff` controls the worker separately.

`OutboxMaxAttempts` must be positive and includes the initial claim. A failure at or above the limit (default 10) sets `QuarantinedUtc` and clears `NextAttemptUtc`. No dispatcher claims that row automatically. Claims abandoned by a crash count as attempts, but lease expiry still permits recovery. Only a recorded failure triggers quarantine.

Monitor deferred and quarantined operations in SQL. For default names, use this query to inspect up to 100 rows without returning bodies, headers or exception text.

```sql
SELECT TOP (100) Id, EndpointName, OutgoingMessageId, AttemptCount, NextAttemptUtc, QuarantinedUtc
FROM MiniBus.Outbox
WHERE DispatchedUtc IS NULL AND (QuarantinedUtc IS NOT NULL OR NextAttemptUtc IS NOT NULL)
ORDER BY QuarantinedUtc DESC, NextAttemptUtc, Id;
```

By default LastError stores only the exception type, including for decode failures. Setting RedactOutboxErrors to false writes sensitive exception details to SQL. This leaves retry timing and quarantine unchanged. On the receiving host, configure the Functions processor's `SensitiveHeaders` and `Recoverability.RedactExceptionMessages` to restrict the inbox header snapshot. These options leave previously stored rows intact.

Inspect `LastError` in a restricted session. Resolve the cause and check for prior broker acceptance before any manual recovery. Preserve the outgoing ID for duplicate detection. SQL cleanup retains the original quarantined row.

## Operating limits

- Dispatchers need routes, contracts and aliases for every row they can claim. [Scope claims by producing endpoint](#sharing-an-outbox-across-endpoints) or use separate tables when routing domains differ.
- The default batch is 100 operations with a five-minute lease. The lease does not renew automatically. By default sends and status updates run sequentially. At three seconds per operation a full batch consumes the entire lease. Measure `minibus.sql_outbox.dispatch.batch_duration` under load, including transport retries. Reduce `DispatcherBatchSize` or increase `OutboxClaimLeaseDuration` if slow batches approach the lease. A longer lease delays crash recovery.
- Alert on quarantine, oldest pending age, repeated attempts and lease expiry. A zero dispatch count alone does not establish an empty outbox.

## Preview and run cleanup

Schedule maintenance explicitly. First inspect the built-in SQL store with SELECT access.

```csharp
var store = services.GetRequiredService<ISqlMiniBusOutboxStore>();
var preview = await store.PreviewCleanupAsync(cancellationToken);
```

`InboxDeletes` and `DispatchedOutboxDeletes` estimate the next batch across all endpoints in the configured tables. Each is capped independently by `CleanupBatchSize`. A null window disables that category. Preview reserves nothing. Call `await store.CleanupAsync(cancellationToken)` separately with DELETE access. It rechecks eligibility and returns the combined number removed. The statements commit independently, so preview again after an interruption. Custom stores must implement preview to support it.

- Keep `InboxRetention` long enough for redelivery and manual replay. Cleanup checks the inbox first. Any outbox row with the same exact endpoint and incoming message ID protects the reservation, even after dispatch. A later pass can remove the expired reservation once the last matching row is gone. The handler can then run again. Disabling dispatched cleanup can retain linked reservations indefinitely. Upgrade every cleanup job before relying on this protection. It cannot restore previously deleted reservations. Inbox maintenance needs SELECT access to the outbox.
- `DispatchedOutboxRetention` starts at the later of dispatch and scheduled delivery. Undispatched rows always survive cleanup, including expired claims and retries due now.
- **Upgrade all cleanup jobs before setting `FailedOutboxRetention`.** Older binaries delete unclaimed, undispatched failures by creation age. The new store uses this window only to count all such rows in `RetriesAtRisk` (scheduled or due), `QuarantinedAtRisk` and `OtherFailuresAtRisk`. Null disables this scan and reports zeros. Monitor storage during prolonged outages.
- Applications own completed saga retention and orphaned claim-check payloads, including writes left behind by SQL rollback. Blob expiry metadata alone cannot establish that deletion is safe. Account for scheduled delivery, outage, quarantine recovery and replay before removing payloads.

## SQL saga persistence

SQL persistence registers SQL-backed `ISagaPersistence` when no custom saga persistence has already been registered. Saga data is stored by saga data type and correlation id using the configured MiniBus serializer. Saves and completions use SQL Server rowversion metadata for optimistic concurrency; stale updates fail with `SagaPersistenceException` and flow through normal message recoverability.

When SQL persistence is registered through dependency injection, `SqlSagaDataSerializer` uses the registered `IMessageSerializer`, matching outbox message serialization. Applications that manually construct `SqlMiniBusPersistenceSessionFactory` should prefer the overload that accepts `IMessageSerializer` so outbox operations and saga data use the same serializer. The older convenience constructors that accept only `SqlOutboxOperationSerializer` are obsolete because they keep saga serialization on `SystemTextJsonMessageSerializer`; use the explicit `SqlSagaDataSerializer` overload when saga data intentionally uses different serialization.

Saga versions returned from `ISagaPersistence.LoadAsync` are opaque concurrency tokens. SQL persistence encodes the SQL Server 8-byte `rowversion` value as base64; callers should only store or pass the token back unchanged to `SaveAsync` or `CompleteAsync`. Missing, blank, invalid-base64, or wrong-length SQL saga version tokens are rejected with `ArgumentException`. Well-formed rowversion tokens that no longer match the stored row, or rows that no longer exist, fail with `SagaPersistenceException`.

During SQL-backed message processing, saga load/create/save/complete operations use the active SQL persistence session. This means saga mutations share the same SQL connection and transaction as the inbox record and outbox rows for that processing attempt. Saga state becomes durable only when the processing transaction commits. If saga handling succeeds but outbox insertion, inbox insertion, or transaction commit fails, the saga mutation rolls back with the rest of the attempt.

The standalone SQL-backed `ISagaPersistence` service remains useful for tests, tooling, and explicit administrative code that needs direct saga lifecycle access. It is not the atomic message-processing path by itself. Custom persistence providers that want the same transactional guarantee must make their active processing session provide saga persistence; otherwise they can only offer their own documented consistency model.

Keep saga data focused on workflow state. Data type renames and shape migrations are application-owned because stored saga rows are keyed by data type identity.

## Verification

When an outbox dispatcher runs in a separate process, configure the same `MiniBusMessageIdentityRegistry` mappings in both the processing and dispatcher service providers. Register the registry before resolving `SqlOutboxOperationSerializer`. The Billing dispatcher shares the Billing endpoint registration.

`MiniBus.Persistence.Sql.Tests` can run SQL Server-backed integration tests through Testcontainers when Podman is available, or against an external SQL Server/Azure SQL database when `MINIBUS_SQLSERVER_TEST_CONNECTION_STRING` is set. If neither path is available, SQL-backed integration tests skip with a clear reason.

See the [Podman test setup](../../README.md#sql-integration-tests) for the macOS socket configuration and full-suite command.

Publishing packages to NuGet is not part of the current repository workflow.
