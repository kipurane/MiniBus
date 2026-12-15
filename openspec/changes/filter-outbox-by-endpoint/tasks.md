# Tasks

## 1. Scope claims

- [x] 1.1 Validate the optional endpoint and filter atomic claims before batching.
- [x] 1.2 Verify separate routes, retry and lease ownership, exact names and default compatibility on SQL Server.

## 2. Delivery

- [x] 2.1 Document shared table rollout and run verification.

## Local verification

Before the filter, Billing dispatched ReserveStock and the scoped worker reclaimed all three expired rows. All five focused checks failed and then passed after the change.

`dotnet test tests/MiniBus.Persistence.Sql.Tests` with Podman passed 133 tests in 9 seconds with zero failures or skips. The temporary SQL Server container was removed. The existing Billing services remained running.

- `OutboxStore_RejectsInvalidDispatcherEndpoint` covers empty, whitespace and overlength values.
- `Outbox_ScopedDispatchersClaimOnlyTheirOwnRoutesBeforeBatching` uses separate Billing and Inventory command maps and a single shared schema. An older due retry retains its error and attempt until Inventory claims it.
- `Outbox_ExpiredClaimsRequireExactEndpointUnlessUnscoped` verifies case and trailing spaces on expired leases and table-wide claims by default.

The [SQL guide](../../../src/MiniBus.Persistence.Sql/README.md#sharing-an-outbox-across-endpoints) covers deployment and rollback.

`python3 eng/verify.py quick solution` passed 571 .NET tests and 53 Python runner tests with no failures or skips. This selection excludes live Azure, SQL Server, SQL tooling, Azurite and emulator workflows including SQL-backed acceptance. The SQL persistence run above overlaps the offline selection.

`python3 eng/verify.py integration --solution --isolated` stopped before startup because container license acceptance was unset. Active consumers prevented shared broker verification. The pull request integration job runs the local infrastructure fixtures separately from live Azure.
