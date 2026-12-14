# Tasks

## 1. SQL claims

- [x] 1.1 Add and validate the optional endpoint setting with invalid-input tests and SQL package configuration guidance.
- [x] 1.2 Filter claims in SQL and verify separate routes, empty polls and default central dispatch against a shared SQL Server schema.

## 2. Verification

- [x] 2.1 Review the change and record isolated solution, release and strict validation results.

## Local verification

- `OutboxStore_RejectsBlankOrOversizedClaimEndpoint` passed in the SQL persistence suite. The [SQL package guide](../../../src/MiniBus.Persistence.Sql/README.md#sharing-an-outbox-table) describes configuration and rollout.
- `Tier2_SharedOutbox_ScopesClaimsBeforeBatchingAndRouting` reproduced the defect before the predicate was added. Billing dispatched one extra message on its second poll. The focused SQL Server rerun and the 33-test acceptance suite passed. The test verifies different Service Bus queue routes with a recording sender, zero Inventory attempts after Billing drains, and both endpoints in one unscoped batch.
- `python3 eng/verify.py integration --solution --isolated` passed in 201 seconds with 645 passed, zero failed, 11 live Azure skips, no excluded tests and no blocked suites. The runner verified 41 SQL Server, 16 SQL tooling, 8 SQL acceptance, 8 Azurite and 4 emulator tests. Cleanup passed in 21 seconds. Preflight confirmed the original stack and listeners on ports 7071–7073 remained available.
- The initial release toolchain check rejected Node 26 before packaging. With Node 24.24.0 and .NET 10.0.404, `python3 eng/verify.py release` passed all five checks and cleanup in 55 seconds.
- Reviewed the SQL parameter binding, batch selection, lease and retry predicates, attempt guards and table-wide cleanup. Strict OpenSpec validation and whitespace checks passed. Evidence is local. Pull requests run quick and release checks in `verify.yml` and required infrastructure cases in `integration.yml`.
