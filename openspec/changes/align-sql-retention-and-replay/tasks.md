# Tasks

## 1. SQL behavior

- [x] 1.1 Protect retained operations and document timing. Verify unequal and disabled windows, interrupted batches and successful replay on SQL Server.
- [x] 1.2 Preserve exact identifiers in tooling. Verify paged reads and timelines across collations and document matching.

## 2. Integration

- [x] 2.1 Run quick, release and isolated solution verification and check service cleanup.

## Verification

### 1.1 Retention and replay

- Before the fix, `Cleanup_RetainsDuplicatesUntilLastDispatchIsGone` observed one premature inbox candidate with dispatched cleanup disabled. After the fix, `dotnet test tests/MiniBus.Persistence.Sql.Tests --filter FullyQualifiedName~Cleanup_` passed all six selected tests on disposable SQL Server with no skips.
- The regression checks duplicate rejection with disabled and longer retention, a failing DELETE trigger, two one-row batches, subsequent inbox release and a new commit with identical outgoing IDs. The large-history, scheduling and batch-limit cases check preview and execution separately. The SQL persistence README explains the extra pass and upgrade limits.

### 1.2 Tooling identity

- Before the fix, `ExactKeys_PagesAndTimelinesSeparateSimilarIds` returned a further inbox cursor after the two expected matches. Both tests selected by `dotnet test tests/MiniBus.Tooling.Sql.Tests --filter FullyQualifiedName~ExactKeys_` passed with no skips after the fix.
- The test runs with Latin1_General_100_CI_AI and Latin1_General_100_CS_AS on identifier and header columns in separate schemas. It checks case, accents and padding on one-row pages, incoming and outgoing lookups, legacy headers, explicit correlation and inferred saga matches. The existing tied-key cursor test verifies padded endpoint and message ordering.
- Two client tests failed on trimmed requests before the change. All 16 passed with `npm test` in ClientApp, including saved search paging and message timeline URL encoding. The SQL tooling README and Pages timeline guide describe exact matching. No layout change.

### 2.1 Local integration

- `python3 eng/verify.py quick` passed 833 .NET, 90 Python and 16 client tests plus the client build. No failures or skips. The offline selection excludes infrastructure fixtures and live Azure.
- `python3 eng/verify.py release` passed all five checks and cleanup in 65 seconds with no failures or skips.
- `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed 952 tests in 167 seconds with zero failures and 17 opt-in live Azure skips. Required cases covered 58 persistence, 23 tooling, 15 SQL acceptance, 13 emulator and 10 Azurite tests. Cleanup passed. Podman listed the same four original services before and after the run.
- PR workflows cover infrastructure fixtures in integration.yml and quick and release in verify.yml. Hosted results and human coverage assessment remain pending.

### Review follow-up for 1.2 and 2.1

After the solution run, only test data, assertions and evidence changed. All 23 SQL tooling integration tests passed again with no failures or skips using `dotnet test tests/MiniBus.Tooling.Sql.Tests --filter FullyQualifiedName~SqlMiniBusToolingReaderIntegrationTests`. The expanded two-collation regression filters both inbox and outbox by endpoint, rejects outgoing case, accent and padding variants, separates message IDs from inferred correlations and checks that the column takes precedence over a conflicting header and malformed JSON does not break filtering. Outbox correlation filtering continues to use the indexed column populated by migration 004. Only inbox searches support legacy header fallback.

The four original containers remained after the final run. All seven original SQL, emulator and storage listeners accepted connections after isolated solution cleanup.
