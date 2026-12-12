# Tasks

## 1. Claim ownership

- [x] 1.1 Reproduce overlapping workers on SQL Server with late transport success and failure.
- [x] 1.2 Guard all status writes and update callers. Verify reclaim, decode failure, current-owner completion, released and terminal states with SQL tests.
- [x] 1.3 Verify rejected results with MeterListener tests and document the new store API and outcome in the SQL guide and changelog.
- [x] 1.4 Measure claim through last update on SQL Server with full batches and document the renewal assessment.

## 2. Integration

- [x] 2.1 Run the SQL and solution suites, review all changes against the scenarios and verify strict OpenSpec validation.

## Verification

Before the fix, the late success and late failure tests failed on SQL Server. After the first worker returned, zero rows still held the second claim.

### Ownership and metrics

- `Outbox_LateSuccessCannotCompleteAnotherWorkersClaim` and `Outbox_LateFailureCannotReleaseAnotherWorkersClaim` passed. The transport callback aged the lease and a second SQL store reclaimed the row. The second claim survived, a third claim found no work and the second worker completed it. Review extended both tests to verify a healthy sibling still dispatched and the batch reported one success and one failure.
- `Outbox_LateDecodeFailurePreservesNewClaim` simulated a new generation in SQL between decoding an unknown identity and recording its failure. The original decode exception remained visible and SQL retained the newer claim without retry metadata.
- `OutboxStore_ClaimsAndUpdatesDispatchState` rejected both updates on an unclaimed row and accepted the first claim's success. `OutboxStore_ReclaimsOperationAfterClaimLeaseExpires` verified the incremented token, stable outgoing ID and successful reclaim. `OutboxStore_ExpiredClaimCanFinishOnceUntilReclaimed` covered late completion without takeover, quarantine and deleted rows.
- `OutboxStore_ReusesDeterministicOutgoingMessageIdAcrossReplay` verified rejection after release and dispatch. `OutboxStore_RetryDelayDoublesAndStopsGrowing` and `OutboxStore_RecordsFailedDispatchMetadataAndLeavesOperationRetryable` confirmed accepted failures still apply retry policy.
- Both `DispatchPendingAsync_LostClaimCountsOneFailureAndNoSuccess` cases passed. The dispatcher submitted exactly one status write with the original attempt, recorded one batch failure and tagged the operation count and duration with `claim_lost`. Existing SQL dispatcher, hosted drain and tooling drain tests passed with the updated store contract.

### Lease measurement

A temporary Release-mode test used the SQL Server 2022 CU14 fixture in Podman, one dispatcher and 100 committed send operations per batch. A stopwatch surrounded `DispatchPendingAsync`, including the claim, sequential simulated sends using `Task.Delay` and all SQL status updates. Each call confirmed 100 successes. After one warm-up batch the test alternated these delays for three rounds.

| Delay per send | Full batch times in ms |
| --- | --- |
| 0 ms | 85, 97, 71 |
| 10 ms | 1369, 1441, 1352 |
| 50 ms | 5612, 5642, 5604 |

The longest observed batch used less than 2% of the default 300-second lease. These local runs do not justify adding automatic renewal. They do not measure broker outages or production tail latency. At three seconds per operation a full default batch exhausts the lease. Monitor batch duration and lost claims, reduce the batch size or lengthen the lease, and reconsider renewal if slow batches persist and crash recovery requires a short lease.

### Integration

Using the [Podman setup](../../../README.md#sql-integration-tests), `dotnet test MiniBus.sln --no-restore -p:UseSharedCompilation=false --filter 'FullyQualifiedName!~ServiceBusEmulatorBillingWorkflowTests'` passed 587 tests with zero failures, including all 126 SQL persistence, 53 SQL tooling and 22 selected acceptance tests. SQL Server and Azurite ran. The 11 live Azure tests skipped without opt-in. The filter excluded four offline emulator tests. Pull request workflows check the packaged SQL schema and select live Service Bus tests separately. Neither runs these SQL regression tests.

`dotnet pack MiniBus.sln -c Release --no-restore -p:UseSharedCompilation=false --disable-build-servers -m:1` passed, including the web client build. The packed SQL assembly and guide matched the Release output and source guide byte for byte. Review found no remaining ID-only status writers. Strict OpenSpec validation and `git diff --check` passed.
