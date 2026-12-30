## 1. Sample processing health

- [x] 1.1 Wire optional observation into both workers and verify counting, safe IDs and partial coverage.
- [x] 1.2 Publish atomic snapshots and verify write failure, staleness and recovery through tooling.
- [x] 1.3 Document local operation and run broader verification.

## Verification

| Task | Evidence | Local result |
| --- | --- | --- |
| 1.1 | Both Program.ConfigureServices methods register SampleProcessingHealth. SampleExporter_ObservesInventoryRetriesAndDeadLetterThroughBothHosts runs an actual Inventory processor with a failing handler, observes dead-letter settlement and reads the combined Billing file. | Focused acceptance test passed with three immediate retries and one failure for the original ID. |
| 1.1, 1.2 | SampleExporter_ReportsCoverageThroughDoctorAndHealth and SampleExporter_ReportsCoverageThroughDashboard share SampleHealthScenario. It checks disabled registration, missing Inventory, measured zero, rejected private IDs, endpoint filtering, both retry kinds, propagated failure and dead letter. It adds a retry, blocks the temporary path, checks the retained file and the next successful count, verifies a valid zero alongside a rejected ID, simulates a stopped Inventory clock six minutes behind, restores publication and corrupts the peer file. | Both focused tests passed through CLI JSON and the dashboard HTTP handler. Doctor telemetry failed for incomplete or stale coverage and passed for fresh zero and positive counts. Other probes were deliberately unconfigured. |
| 1.2 | SampleExporter_PeriodicPublicationRestoresMissingSnapshotAndStopsWithHost starts the service on a short interval, removes the initial snapshot and checks the replacement and shutdown. | Passed. All four focused tests passed after review using dotnet test per project with --filter FullyQualifiedName~SampleExporter. |
| 1.3 | CLI README, sample README links and Pages health section document setup, restart boundaries, unknowns and cleanup. | python3 eng/verify.py quick passed 820 .NET, 90 Python and 16 client tests plus the client build. No failures or skips. Infrastructure suites filtered to integration, live Azure excluded. Existing React tests cover stale and refreshed rendering. |

PR workflows verify quick solution and client checks and run integration separately. Hosted results and human coverage assessment remain pending.

Before review fixes, task 1.3 ran `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` in 192 seconds. It reported 932 passed, one failed and 17 live Azure skips. All 72 acceptance cases passed, including 12 emulator and 13 SQL reference cases. The runner removed the three isolated services and their network. The existing SQL cleanup test timed out inserting its large fixture at SqlServerIntegrationTests.cs line 1449. A separate `dotnet test tests/MiniBus.Persistence.Sql.Tests --no-build --filter FullyQualifiedName~Cleanup_PreviewsOneBatchAcrossLargeHistoryAndPreservesCompletedSagas` with the disposable SQL fixture passed (1 passed, 0 failed, 0 skipped, 3 seconds). The original solution run remains failed.

Final task 1.3 verification after both reviews used the same isolated solution command. It passed in 147 seconds with 934 passes, 0 failures and 17 opt-in live Azure skips. Required cases passed across the emulator (12), SQL reference workflow (13), SQL persistence (57), SQL tooling (22) and Azurite (10). The runner removed the three isolated services and their network. Both reviewers rechecked the fixes for asynchronous I/O, diagnostics, independent counts and recovery assertions.
