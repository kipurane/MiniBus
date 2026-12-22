# Tasks

## 1. SQL retention

- [x] 1.1 Protect work and preview counts. Verify SQL outage, scheduling, replay, disabled windows and batch limits on large history.
- [x] 1.2 Exercise completed saga and orphan payload boundaries during maintenance in integration tests.
- [x] 1.3 Document preview, retention migration and lifecycle ownership. Review doctor guidance and run CLI tests.

## Verification

Focused local checks used Billing SQL Server with per-test schemas. The filter
`FullyQualifiedName~Cleanup_|FullyQualifiedName~Outbox_DueTransportRetry` in
`dotnet test tests/MiniBus.Persistence.Sql.Tests --no-restore` passed 6, failed 0,
skipped 0 in 3 seconds. Other cases were excluded from this focused run.

### 1.1

- Before the fix, `Outbox_DueTransportRetryYieldsToWaitingRowAndQuarantinesAtLimit` lost one retry during simulated transport failure. It now previews one exposed retry, retries with the original ID, reaches quarantine and preserves that row through another cleanup.
- `Cleanup_RechecksSchedulesAndKeepsReplayReservationsDuringOutages` distinguishes due retries, legacy failures, claims and pending rows. Moving delivery into the future after preview prevents both deletes. `Cleanup_RemovesOnlyExpiredEligibleRowsWithinBatchLimit` verifies expired and fresh inbox keys through IsProcessedAsync.
- `Cleanup_DisabledWindowsNeedNoConnectionAndNegativeWindowsFailBeforeDeletion` checks the no-op and invalid-window paths. `Cleanup_PreviewsOneBatchAcrossLargeHistoryAndPreservesCompletedSagas` previews 500 deletes per table without mutation, then confirms 99,500 of 100,000 rows remain in each. This synthetic history checks bounds, not production latency.

### 1.2

The large-history test also verifies the aged completed saga remains.
`Cleanup_LeavesOrphanedClaimCheckPayloadAfterProducerRollback` records a payload
write through the SQL producer, verifies rollback leaves no outbox row and
checks the orphan survives maintenance. This uses a recording payload store.
SQL cleanup has no Blob deletion API.

### 1.3

Reviewed the root README, SQL package preview example and doctor upgrade
warning against SqlMiniBusOutboxStore.RunCleanupAsync and Deployment.Evaluate.
`dotnet test tests/MiniBus.Tooling.Cli.Tests --no-restore` passed 64, failed 0,
skipped 0. Doctor remains conservative about mixed versions.

### Integration

Local `./eng/test-integration.sh --isolated --solution` was blocked before
startup without run-specific license acceptance. No resources were created.
Live Azure is excluded. The PR integration workflow requires SQL Server,
Azurite and emulator tests separately from the offline checks.
