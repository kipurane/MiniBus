# Tasks

## 1. Keyed producer

- [x] 1.1 Add migration and writer API. Exercise concurrent commit, rollback, unkeyed compatibility, invalid inputs, scopes and expiry on SQL Server.
- [x] 1.2 Compare frozen requests and test conflicts and lost acknowledgements after cleanup with claim-check enabled.
- [x] 1.3 Document deployment, retries, expiry and business ownership in the SQL guide and Pages. Check against public usage.

## 2. Integration

- [x] 2.1 Verify the solution with isolated services, quick checks and packaged schema.

## Verification

### PR 100 review fixes

`ACCEPT_EULA=Y python3 eng/verify.py sql --filter Producer_` first reproduced both defects on 1726509 (11 passed, two failed). After fixes all 13 selected cases passed in 30.3 seconds, zero failed or skipped. Both isolated runs cleaned up. Other fixtures were excluded by the filter.

- 1.1 `Producer_EquivalentSqlNamesAndEmptyHeadersReuseOriginalId` exercises independently built messages without correlation or causation. It checks SQL-resolved schema and table variants when they identify the same object. The original implementation returned a fresh ID for the table case variant. `ResolveOutboxAsync` now uses catalog spelling. The separate-outbox test still returns independent IDs. `Producer_RejectsCapturedOperationsBeforeWriting` originally accepted a handler snapshot. Both writer methods now reject it and leave both tables empty.
- 1.1 `Producer_LocksMissingKeyBeforeUploading` pauses the first upload before either row exists. A second connection receives SQL lock timeout 1222 without starting another upload. After commit, retry returns the original ID with one upload and one outbox row. The expiry test checks the old ID and payload alongside the new ID. Invalid keys leave both tables empty before valid requests start.
- 1.2 The cleanup test now rejects a changed body with one upload and zero outbox rows before matching the original retry. The schedule conflict test retries the original schedule to verify its ID is intact. The query returns an explicit match flag and uses a named retention interval.
- 1.3 The SQL guide describes catalog resolution, stable table names and original message inputs. Independent spec and standards reviewers rechecked the fixes without outstanding findings.
- 2.1 `python3 eng/verify.py quick` passed 866 .NET, 96 runner and 20 client tests, zero failures or skips, plus the client build. Quick excludes the infrastructure fixtures and live Azure. `python3 eng/verify.py release` passed in 52.3 seconds including cleanup. `python3 eng/verify-sql-package.py` verified all seven scripts and built consumers on SDKs 10 and 11.
- 2.1 `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed in 158.9 seconds including successful cleanup. 994 passed, zero failed, 17 live Azure cases skipped. All 128 required cases passed (67 SQL Server, 23 SQL tooling, 15 SQL acceptance, 13 emulator, 10 Azurite). Totals overlap earlier selections. Hosted results and human coverage assessment remain pending.

### Initial implementation at 1726509

`ACCEPT_EULA=Y python3 eng/verify.py sql --filter Producer_` passed all 10 selected SQL Server tests after review in 27.7 seconds with no failures or skips. Other fixtures were excluded. Isolated SQL cleanup passed. The initial nine-test run preceded the additional outbox case.

- 1.1 Migration 007 and `SqlMiniBusOutboxWriter.EnqueueOnceAsync` use transaction-held locks and a single INSERT with OUTPUT INTO. In `SqlServerIntegrationTests`, `Producer_ConcurrentRetryWaitsForCommitAndReturnsOriginalId` checks two connections, one business write, one dispatchable row and a duplicate response. `Producer_RollbackReleasesKeyAndExpiryAllowsFreshRequest` checks both tables after rollback, the SQL lifetime and replacement with the old outbox row retained. `Producer_ValidatesKeysAndSeparatesExactScopes` exercises blank, malformed and zero-lifetime inputs and exact endpoint, operation and key differences. `Producer_OutboxesSharingOneKeyTableHaveIndependentIds` checks two table names and retries. Existing `Producer_CommitPersistsBusinessDataAndDistinctOperationsWithoutInbox` covers unkeyed calls.
- 1.2 `SqlProducerReservation.Create` compares the frozen payload before external storage. `Producer_ConflictingRequestsLeaveOriginalAndTransactionIntact` varies body, contract, headers, kind and due time then commits. `Producer_LostCommitResponseAfterCleanupReusesIdWithoutAnotherUpload` discards the response, removes the row and retries with a new connection and writer. Reordered headers and a different supplied message ID yield the original ID, one payload upload and no replacement row.
- 1.3 Compared the SQL package README example and Pages link with the tested public signature and transaction ownership. Checked script order through 007 in the root and infrastructure guides. Both independent reviews rechecked the fixes for scope coverage, malformed Unicode, locking method name, SQL privileges and retry guidance. Human coverage assessment remains pending.
- 2.1 `python3 eng/verify.py quick` passed 866 .NET, 96 runner and 20 client tests with zero failures or skips and a successful client build. It filters out live Azure and the five infrastructure suites. The initial release copy omitted untracked files. After staging the new files, `python3 eng/verify.py release` passed clean and incremental packages, consumers, publish and cleanup in 42.3 seconds. `python3 eng/verify-sql-package.py` verified seven scripts against source and built consumers on SDKs 10.0.405 and 11.0.101.
- 2.1 `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed in 146.9 seconds including cleanup. 991 passed, zero failed, 17 opt-in live Azure skips. All 125 required cases ran (64 SQL Server, 23 SQL tooling, 15 SQL acceptance, 13 emulator, 10 Azurite). These totals overlap quick and focused runs. PR workflows integration.yml and sql-package.yml cover the infrastructure fixtures and package consumers respectively. Hosted results remain unverified.
