## 1. Deterministic handler IDs

- [x] 1.1 Test ambiguous pairs, stable regeneration, ordinary compatibility and pending replay.
- [x] 1.2 Implement versioned encoding and document compatibility. Run verification.

## Verification

**1.1** Before the fix, `SqlServerIntegrationTests.HandlerIds_DisambiguatePipesAndPreserveStoredAndOrdinaryIds` failed at the unique outgoing index for Billing / EU|123 and Billing|EU / 123. The focused SQL Server run passed with no skips. Two fresh schemas verify regeneration, a separately calculated legacy value checks ordinary compatibility, and a seeded legacy ID plus both new IDs survive claim expiry and reclaim.

**1.2** `SqlMiniBusPersistenceSession.CreateOutgoingMessageId` selects a versioned JSON array encoding for tuples containing pipes and retains the old calculation otherwise. The final 1.1 test seeds a pending pipe-containing operation under schema 005 before running 006, checks both generated IDs across fresh schemas and checks every stored ID on reclaim. The SQL README and changelog explain the risk of intentionally reprocessing historical inputs after inbox expiry.

### Local verification for 1.2

- Final filtered SQL Server runs passed 56 persistence, 22 tooling and 13 SQL-backed acceptance tests with zero failures or skips. Six focused cases also passed separately on each of two temporary databases with default collations Latin1_General_100_CI_AI and Latin1_General_100_CS_AS. Both databases were dropped.
- Final `python3 eng/verify.py quick` passed 739 .NET, 61 Python and 15 client tests with no failures or skips. The offline selection excludes infrastructure fixtures and live Azure. The existing Aspire CLI bundle warning remained.
- Final `python3 eng/verify.py release` passed clean and incremental packages, consumers, publish and cleanup in 62 seconds. A temporary Git index included the new files in the release copy. `python3 eng/verify-sql-package.py` verified six scripts and built fresh consumers under SDKs 10 and 11.
- Earlier `./eng/test-integration.sh --isolated --solution` passed 842 tests in 129 seconds, zero failures, 17 opt-in live Azure skips. Cleanup passed and the original Billing services remained reachable. After independent review the affected SQL suites above were rerun, including the additional cursor regression. The emulator and Azurite results are from the earlier run.
- Hosted CI was not run. PR workflows cover integration, verification and SQL package consumers. Human coverage assessment and archival remain pending.
