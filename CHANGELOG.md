# Changelog

All notable MiniBus package changes should be recorded here before release.

## Unreleased

### Added

- [Dead-letter recovery](src/MiniBus.Tooling.AzureServiceBus/README.md) supports session-required queues and dedicated retry queues when the delivery carries a valid broker session ID.

- SQL-backed handlers can inject [`ISqlMiniBusCommandFactory`](src/MiniBus.Persistence.Sql/README.md#handler-sql-commands) to commit business writes with the inbox, saga and outbox.

### Breaking Changes

- Stop SQL processors, writers and dispatchers, back up the database and [apply all scripts through 006](src/MiniBus.Persistence.Sql/README.md#setup). Inbox and saga keys now distinguish case, accents and trailing spaces. New handler operations with pipe-containing identity fields use [versioned outgoing IDs](src/MiniBus.Persistence.Sql/README.md#identity-constraints). Pending rows retain their IDs.

- [Permanent failures](src/MiniBus.AzureFunctions/README.md#permanent-failures-and-retry-limits) now bypass retries. Check identity mappings, retry counters and claim-check metadata before upgrading. Committed duplicates still skip processing. Review the [sensitive headers](src/MiniBus.AzureFunctions/README.md#sensitive-data) excluded by default from new operations, audit and inbox snapshots. Shared immediate retry budgets and exception redaction are opt-in.

- Functions registration and processor construction reject `EnableInbox = false` with `EnableOutbox = true`. Keep both enabled for durable delivery. Disabling both now bypasses the processing session, including its shared saga transaction. See [persistence settings](src/MiniBus.AzureFunctions/README.md#sql-inbox-and-outbox-persistence).

- SQL outbox stores and direct callers must replace `MarkDispatchedAsync` and `MarkFailedAsync` with `TryMarkDispatchedAsync` and `TryMarkFailedAsync`. Pass the claimed operation's `AttemptCount` after its ID. A `false` result means the claim is no longer current. Stop older workers before upgrading. Dispatcher entry points are unchanged. See [claim ownership](src/MiniBus.Persistence.Sql/README.md#claim-ownership).

- Script `005-outbox-retries.sql` adds retry scheduling and quarantine. Failed operations now retry with per-row backoff and enter quarantine on a recorded failure at the attempt limit. Configure `OutboxInitialRetryDelay` and `OutboxMaxAttempts` and [monitor quarantined rows](src/MiniBus.Persistence.Sql/README.md#retries-and-quarantine).

- `MiniBusProcessor` now requires a provider that supports `IServiceScopeFactory` when constructed directly. The standard Functions registration already supplies one. Scoped services are shared only within a processing attempt and disposed asynchronously before the next retry or return.

- Event consumers using delayed retries must configure `MapDelayedRetry<TEvent>` with an endpoint-owned queue. The scheduler no longer falls back to the publish topic. Each delayed attempt has its own broker ID and matching `MiniBus.MessageId`. Use `MiniBus.OriginalMessageId` to identify the original inbox entry across attempts.

- `ISagaPersistence.SaveAsync` and `ISagaPersistence.CompleteAsync` now require a non-null, non-whitespace `string version` concurrency token. The token is returned by `LoadAsync` and must be passed back unchanged when saving or completing existing saga data. Implementations should reject missing or malformed tokens with `ArgumentException` and report stale or missing saga state with `SagaPersistenceException`.

  Downstream `ISagaPersistence` implementations must update their method signatures from `string? version` to `string version` and remove any blind update behavior that treated `null` as "skip optimistic concurrency." Callers that save or complete saga state directly must first load the saga data and use the returned version token.

  This change is part of the saga processing reliability boundary work. It must ship in a breaking release line. If MiniBus is still pre-1.0 when released, call it out prominently in the preview release notes; if MiniBus has reached 1.0 or later, release it in the next major version.

### Deprecated

- `SqlMiniBusPersistenceSessionFactory` constructors that accept `SqlOutboxOperationSerializer` without an explicit `SqlSagaDataSerializer` are obsolete. Use the `IMessageSerializer` constructors to share one serializer for outbox operations and saga data, or the explicit serializer constructor when saga serialization intentionally differs.
