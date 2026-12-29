## 1. Rolling upgrade rehearsal

- [x] 1.1 Exercise expansion, mixed workers and cross-version duplicates with persisted effects.
- [x] 1.2 Roll back with pending work and verify continued saga progress and drain.
- [x] 1.3 Document rollout order, verification and rollback blockers.

## Verification

After independent review, the final focused `dotnet test tests/MiniBus.AcceptanceTests --no-restore --filter FullyQualifiedName~RollingUpgrade` ran inside the integration runner's isolated stack. One passed in 947 ms, zero failed or skipped, all other cases excluded. Compose teardown succeeded.

- **1.1** — `ServiceBusEmulatorBillingWorkflowTests.RollingUpgrade_ResumesInvoicesAcrossMixedWorkersAndRollback` calls `RollingUpgradeScenario.RunAsync`. Two V1 invoices each had a balance of one and a pending command before ALTER TABLE. V2 dispatched the pair. Concurrent V1 and V2 processing raised both balances to three and recorded the V2 fallback source. After exchanging and replaying both message IDs, both completed again with four inbox and four invoice rows, unchanged saga IDs and balances, two dispatched rows and two pending.
- **1.2** — In the same run V2 was disposed and V1 completed another replay of V2's committed input. AssertInvoiceStateAsync confirmed unchanged invoice rows, inbox, saga IDs, balances and pending and dispatched counts before V1 dispatched both outstanding commands. The V2 payload retained its mobile source. V1 processed both on the expanded schema. The original sagas each reached seven, with six invoice entries, six inbox rows, four dispatched operations and zero pending. A further dispatch returned zero.
- **1.3** — Reviewed README.md “Rolling upgrades and rollback”, the acceptance README and docs/index.html against the scenario. They describe schema expansion, reader and writer order, stopping writes, checking outstanding work and delaying destructive changes. The test covers application revisions within one process on the current MiniBus version. Framework migrations and hosted deployment are outside this rehearsal.

**1.1–1.2** — `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed in 159 seconds (final run ca4dab0d06bf411a8bb166e24435b723). 927 passed, 0 failed, 17 opt-in live Azure skips, no filtered exclusions or blocked checks. Required cases passed for emulator (12), SQL acceptance (13), SQL persistence (57), SQL tooling (22) and Azure Storage (10). Cleanup passed. The pull request integration workflow uses the same required emulator fixture through verify.py integration. Hosted CI and human coverage assessment pending.
