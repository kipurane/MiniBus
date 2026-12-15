# Tasks

## 1. Capture

- [x] 1.1 Register the writer and share SQL insertion. Verify commit, rollback, metadata, cancellation and invalid inputs against SQL Server.
- [x] 1.2 Verify ambiguous dispatch and stable replay through the existing dispatcher.

## 2. Delivery

- [x] 2.1 Document ownership, source markers, polling and idempotency.
- [x] 2.2 Verify the solution with isolated services and review the diff.

## Verification

The [SQL Server tests](../../../tests/MiniBus.Persistence.Sql.Tests/SqlServerIntegrationTests.cs) passed all four producer cases in the isolated solution run.

- `Producer_CommitPersistsBusinessDataAndDistinctOperationsWithoutInbox` resolves the registered writer and checks send, publish, schedule, distinct IDs, custom schema, correlation, endpoint and absence of an inbox row.
- `Producer_RollbackDiscardsBusinessDataAndOutgoingWork` rolls back both writes on the caller's transaction.
- `Producer_RejectsInvalidOrCancelledWritesWithoutTakingOwnership` covers blank and oversized endpoints, missing schedule time, stale delivery headers, cancellation and a completed transaction.
- `Producer_AmbiguousDispatchRetriesSameCommittedOperation` simulates acceptance followed by a timeout at the transport boundary. Real SQL failure and retry updates preserve the row, ID and body and record success on attempt two.

The [SQL guide](../../../src/MiniBus.Persistence.Sql/README.md#http-requests-and-workers) documents caller ownership and request idempotency. Review confirmed that only the receiver session inserts inbox rows and wakes the dispatcher after a MiniBus-owned commit. The producer uses the existing serialized row format and never calls the transport.

`python3 eng/verify.py integration --solution --isolated` passed in 209.5 seconds with 656 passed, zero failed and 11 opt-in live Azure skips. All 85 required cases ran, including 47 SQL Server, 16 SQL tooling, 10 SQL-backed acceptance, four emulator and eight Azurite tests. Cleanup passed and Podman showed the original Billing containers still running. The PR integration workflow discovers all four producer tests through the SQL Server fixture.

`python3 eng/verify.py release` initially stopped at the Node.js 26 toolchain check. With cached Node.js 24.24.0 and SDK 10.0.405 the release run passed in 75.7 seconds including clean and incremental packages, consumer checks, publish and cleanup.

`python3 eng/verify.py quick solution` passed 571 .NET tests and 53 runner checks with zero failures or skips. This selection excludes live Azure and the five required infrastructure suites. Its .NET results overlap the isolated solution run.
