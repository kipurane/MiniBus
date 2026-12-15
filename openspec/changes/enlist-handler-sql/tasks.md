# Tasks

## 1. Transaction boundary

- [x] 1.1 Bind the scoped SQL command factory after reservation and clear it before commit or on failure. Verify inactive and disabled use.
- [x] 1.2 Verify SQL rollback after saga work, fresh redelivery, duplicate suppression and caller-owned rollback and commit.

## 2. Delivery

- [x] 2.1 Document registration, lifetime and ownership. Review the diff, run solution verification and validate the change.

## Verification

The [acceptance suite](../../../tests/MiniBus.AcceptanceTests/ReferenceSolutionAcceptanceTests.cs) passed all 36 tests, including the following checks.

- `HandlerSql_RejectsCommandsOutsideProcessingAndWithPersistenceDisabled` verified that registration alone cannot create a usable command.
- `Tier2_HandlerSql_RollsBackWithSagaAndOutboxThenCommitsOnce` rejected a scheduled outbox insert with a SQL check constraint. All four tables were empty after failure. Redelivery and a duplicate left one row per table and only two handler invocations.
- `Tier2_HandlerSql_ImmediateRetriesUseFreshTransactions` failed a later handler twice. All three scoped factories became inactive and only the successful attempt persisted rows.
- `Tier2_HandlerSql_LeavesTransactionCompletionToCaller` rolled back and then committed through the caller's transaction. The scoped factory was inactive before the caller completed each transaction.

Review traced the optional Core binding from inbox reservation through the downstream pipeline. The binding ends before commit and unwinds on exceptions. Disabled and duplicate paths bypass it. The PR integration workflow discovers the SQL facts through the existing acceptance class.

`python3 eng/verify.py integration --solution --isolated` passed in 212 seconds. The solution reported 647 passed, zero failed, 11 opt-in live Azure skips and no filtered exclusions. All 79 required cases passed (4 emulator, 10 SQL acceptance, 41 SQL persistence, 16 SQL tooling and 8 Azurite). Cleanup passed. Podman showed no remaining containers for the isolated project and the original Billing containers and three sample hosts remained available.

The initial release toolchain check blocked on Node.js 26. With cached Node.js 24.24.0 on PATH, `python3 eng/verify.py release` passed in 66.5 seconds, including clean and incremental packs, publish and cleanup. Strict OpenSpec validation and whitespace checks passed.
