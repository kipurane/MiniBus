# MiniBus.Tooling.Sql

SQL Server/Azure SQL provider for MiniBus operational tooling.

This package maps the existing MiniBus SQL inbox, outbox, and saga tables into `MiniBus.Tooling.Core` read models. It supports local troubleshooting filters over endpoint, message id, correlation id, status, and time windows where the SQL state can answer those filters.

List and timeline searches distinguish case, accents and trailing spaces in endpoint names, message IDs and correlation IDs. Copy the full value. SQL applies these filters before page limits, including for legacy inbox correlations stored in headers.

The bounded outbox drain action wraps the existing `SqlMiniBusOutboxDispatcher` so dispatch semantics stay centralized in `MiniBus.Persistence.Sql`.

## Outbox recovery

Apply the SQL scripts through `006-exact-keys.sql` before using outbox or timeline queries. Restart inbox pagination after upgrading. Tied timestamps now use the exact binary endpoint and message keys for ordering and continuation. Status filters run before the row limit. Each query uses SQL Server UTC time.

| Status | Meaning |
| --- | --- |
| Dispatched | Dispatch was recorded. |
| Quarantined | Automatic dispatch has stopped. |
| ExpiredClaim | The claim is older than the configured lease. Another worker may reclaim it. |
| Claimed | A worker holds the claim or its expiry is unknown. A previous retry date may still be present. |
| RetryScheduled | The next attempt is in the future. |
| RetryDue | The next attempt time has arrived. |
| Failed | A legacy error has no retry or quarantine timestamp. |
| Pending | No claim, retry, failure or terminal state is recorded. |

Set `MiniBusSqlToolingOptions.OutboxClaimLeaseSeconds` to the dispatcher's lease rounded up to whole seconds. Leave it unset if the lease is unknown or varies across inspected endpoints. In that case claimed rows have a claim age and null `ClaimExpired`, and the reader reports the ExpiredClaim filter as unsupported. The fixed failure summary hides exception text.
