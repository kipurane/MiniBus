# Tasks

## 1. SQL outbox retries

- [x] 1.1 Reproduce starvation on SQL Server with a full failed batch at sizes one and greater than one.
- [x] 1.2 Add the migration, validated settings and store transitions. Verify upgrade, progress, backoff, replay, quarantine and lease recovery with SQL and option tests.
- [x] 1.3 Document defaults, migration and SQL inspection in the SQL guide and release notes. Check the packed script in fresh consumers.

## 2. Integration

- [x] 2.1 Run the SQL package tests with SQL Server and review the diff against the scenarios. Check strict OpenSpec validation.

## Verification

The full MiniBus.Persistence.Sql.Tests project passed all 120 cases with zero skips using SQL Server 2022 CU14 via Podman. Both progress tests failed before the fix on the second drain, which claimed the same unknown identities again.

- `Outbox_SingleUnknownIdentityYieldsToWaitingOperation` and `Outbox_FullUnknownIdentityBatchYieldsToWaitingOperation` passed at batch sizes one and three. The second drain dispatched the waiting operation while all failed rows remained deferred with one attempt each.
- `Outbox_DueTransportRetryYieldsToWaitingRowAndQuarantinesAtLimit` verified progress even after the delay elapsed, quarantine on attempt two and retention through default cleanup. `Outbox_UnknownIdentityQuarantinesOnFirstFailureWhenLimitIsOne` verified the decode error, claim release and exclusion from later claims.
- `OutboxStore_RetryDelayDoublesAndStopsGrowing` verified the configured delay and cap using SQL timestamps. `OutboxStore_ReusesDeterministicOutgoingMessageIdAcrossReplay` verified early exclusion, due replay and success cleanup.
- `Outbox_UpgradePreservesPendingAttemptsAndAllowsReplay` applied scripts twice over a populated older table and dispatched the existing row on attempt 13. `OutboxStore_ReclaimsOperationAfterClaimLeaseExpires` verified that a one-attempt limit still permits crash recovery.
- `OutboxRetryPolicy_HasBoundedDefaults` and all five `OutboxStore_RejectsInvalidRetryPolicy` cases passed. Existing mixed-identity, cleanup and hosted dispatch tests passed.
- `dotnet pack MiniBus.sln -c Release --no-restore -p:UseSharedCompilation=false` succeeded. `python3 eng/verify-sql-package.py` verified all five scripts against source and built fresh consumers with build action None on SDKs 10.0.405 and 11.0.101. CI runs the consumer check. The live Azure workflow selects only Service Bus integration tests.
- All five `SqlBackedReferenceSolutionAcceptanceTests` passed with zero skips, including Billing dispatch and claim-checked SQL replay. Only this SQL-backed class was selected in the acceptance project. Emulator and live Azure scenarios were outside this SQL change.
- Review tightened the timing assertions to use SQL clock bounds and checked first-failure quarantine separately. Strict OpenSpec validation passed. The separate claim-token backlog item still covers stale workers after lease expiry.
