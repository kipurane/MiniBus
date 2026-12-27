## 1. Exact SQL keys

- [x] 1.1 Cover exact inbox, dispatcher and saga matching and upgrade from 005 with SQL regression tests.
- [x] 1.2 Implement migration, persistence and deployment checks. Document upgrade and run verification.
- [x] 1.3 Guard pre-upgrade saga creation and verify each migration pass, neighboring saga versions and exact inbox cursor ties.

## Verification

**1.1** In the local SQL run, `Tier2_ExactKeys_RunsHandlerOncePerDistinctMessageId` initially observed one call instead of two. It now verifies a handler call and inbox count per unique ID and suppression on every repeat. `ExactKeys_UpgradePreservesRowsAndSeparatesSimilarIdentities` checks two sets of SQL column collations (CI_AI and CS_AS), a 005 reservation and saga, failure before 006, two migration passes, type differences, case, accents, trailing spaces, exact duplicates, updates and scoped claims. `ExactKeys_RejectsTruncationAndProtectsOnlyTheMatchingReservation` covers oversized parameters and cleanup. `Doctor_DetectsSchemaDriftAndOnlyUndispatchedOrphans` and `ValidateSchemaAsync_RequiresRetryUpgradeOnlyForOutboxAndNeverMigrates` check deployment inspection. All five focused tests passed on local SQL Server without skips. The fixture varies the key column collations within isolated schemas on one server.

**1.2** Migration `006-exact-keys.sql` rebuilds the two indexes over binary projections. `SqlMiniBusPersistenceSession`, `SqlSagaPersistenceOperations`, `SqlMiniBusOutboxStore` and `SqlDeploymentInspector` use the new key definitions for reservation, saga access, cleanup and inspection. The SQL README covers rollout, rollback and identity semantics. The existing scoped claim filter passed the new exact-match tests.

**1.3** Independent review identified tied inbox cursor positions and saga writes on 005. The new tests initially reproduced incorrect text ordering and a duplicate-key error (2601) instead of the migration guard (51006). `SqlSagaPersistenceOperations.CreateAsync` now checks for the migrated key. `ExactKeys_UpgradePreservesRowsAndSeparatesSimilarIdentities` checks readiness and preserved rows after each pass, distinguishes stale and missing sibling keys and verifies unchanged saga state. `SqlMiniBusToolingReader.ExecuteInboxAsync` and `AddCursor` use the same binary ordering. `ExactKeys_InboxCursorVisitsEachPaddedKeyOnce` verifies one-row pages across padded endpoints and IDs, through the final null cursor. All five focused review tests passed. Both reviewers rechecked the fixes without outstanding findings.

### Local verification for 1.2

- Final filtered SQL Server runs passed 56 persistence, 22 tooling and 13 SQL-backed acceptance tests with zero failures or skips. Six focused cases also passed separately on each of two temporary databases with default collations Latin1_General_100_CI_AI and Latin1_General_100_CS_AS. Both databases were dropped.
- Final `python3 eng/verify.py quick` passed 739 .NET, 61 Python and 15 client tests with no failures or skips. The offline selection excludes infrastructure fixtures and live Azure. The existing Aspire CLI bundle warning remained.
- Final `python3 eng/verify.py release` passed clean and incremental packages, consumers, publish and cleanup in 62 seconds. A temporary Git index included the new files in the release copy. `python3 eng/verify-sql-package.py` verified six scripts and built fresh consumers under SDKs 10 and 11.
- Earlier `./eng/test-integration.sh --isolated --solution` passed 842 tests in 129 seconds, zero failures, 17 opt-in live Azure skips. Cleanup passed and the original Billing services remained reachable. After independent review the affected SQL suites above were rerun, including the additional cursor regression. The emulator and Azurite results are from the earlier run.
- Hosted CI was not run. PR workflows cover integration, verification and SQL package consumers. Human coverage assessment and archival remain pending.
