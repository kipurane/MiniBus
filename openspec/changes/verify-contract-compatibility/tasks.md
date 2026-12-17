## 1. Compatibility fixtures

- [x] 1.1 Process a queued alias with older JSON and reject an incompatible field without invoking the handler.
- [x] 1.2 Replay frozen outbox columns through the dispatcher and receiver, preserving identity, bytes and outgoing ID.
- [x] 1.3 Read prior saga JSON and verify current saves retain state and new fields.

## 2. Upgrade guidance

- [x] 2.1 Document rollout, rollback, migration and the limits of aliases. Run focused and broader checks.

## Verification

Focused run of `dotnet test tests/MiniBus.AcceptanceTests --no-restore --filter FullyQualifiedName~ContractCompatibility` with local SQL Server Testcontainers passed all four cases in 11 seconds, with zero failures or skips. Other tests were filtered out.

| Task | Evidence |
| --- | --- |
| 1.1 | In [ContractCompatibilityTests](../../../tests/MiniBus.AcceptanceTests/ContractCompatibilityTests.cs), `ProcessAsync_QueuedAliasBindsEarlierJsonToCurrentContract` completed and delivered one order with the prior values and a null warehouse. `ProcessAsync_QueuedAliasCannotConvertAnObjectToAQuantity` dead-lettered the incompatible body without completion or a handler call. |
| 1.2 | `Tier2_ContractCompatibility_ReplaysLegacyOutboxRow` dispatched a directly inserted SQL row to the current route with the original identity headers, bytes and outgoing ID. The processor handled the recorded envelope and a second poll sent nothing. |
| 1.3 | `Tier2_ContractCompatibility_ResumesLegacySaga` loaded prior JSON under the unchanged assembly-qualified key, saved with the original version and reloaded the reserved count, ID and new warehouse with an advanced version. |
| 2.1 | [Upgrading a contract](../../../README.md#upgrading-a-contract) covers reader deployment order, rollback compatibility, explicit payload conversion and migration of saga keys and state. Reviewed against `PrepareStoredBody` and `SqlSagaPersistenceOperations.LoadAsync`. |

The fixtures are synthetic. They use a recording sender and do not test a production data migration. The pull request solution job includes the queued cases. The required integration runner discovers the SQL cases in `SqlBackedReferenceSolutionAcceptanceTests`.

Local checks for 2.1 and regression coverage for 1.1–1.3 passed.

- `python3 eng/verify.py quick solution` passed 59 Python and 634 .NET tests with zero failures or skips. The filter excluded the five infrastructure suites and live Azure.
- `./eng/test-integration.sh --isolated --solution` passed 722 tests in 105 seconds with zero failures and 11 opt-in live Azure skips. All 88 required cases ran, including 12 SQL acceptance tests. The runner removed its isolated stack. No required suite was blocked.
