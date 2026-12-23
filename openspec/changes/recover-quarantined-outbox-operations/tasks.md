## 1. SQL recovery

- [x] 1.1 Install and test restricted preview, confirmation, concurrency and atomic audit.
- [x] 1.2 Exercise acceptance before a crash, quarantine and replay with stable identity.
- [x] 1.3 Document deployment, reconciliation and recovery and verify the solution.

## Verification

- 1.1 — `docs/recover-outbox.sql` installs the optional table, rowversion and procedure. `Recovery_RequiresPermissionCurrentPreviewConfirmationReasonAndDurableAudit` checks denied guest access, ineligible claims, missing inputs, wrong ID, changed row, recorded conflict, rollback on audit rejection, consumed ticket and single-row release with a quarantined sibling. The successful path ran as the test database owner. Production grants and individual login provisioning remain deployment responsibilities.
- 1.2 — `Recovery_AfterAcceptedSendAndLostClaimReplaysSameIdAndReceiverDetectsDuplicate` records a send and commits the receiver inbox, omits the dispatch update to simulate a crash, expires the lease and fails the next claim. It verifies quarantine, the audit metadata, two recorded sends with matching identity and body, attempt three, one dispatch completion and a rejected second inbox reservation. Transport acceptance is simulated. SQL persistence and the final dispatch loop are real.
- 1.1 and 1.2 — `dotnet test tests/MiniBus.Persistence.Sql.Tests --filter FullyQualifiedName~SqlServerIntegrationTests.Recovery_` passed both cases on SQL Server, zero failures or skips.
- 1.3 — [Operator runbook](../../../docs/recover-outbox.md) covers DBA setup, individual access, inspection before release, confirmation, ambiguous outcomes and duplicate investigation. Reviewed the examples against the procedure parameters and audit columns.
- 1.3 — `./eng/test-integration.sh --isolated --solution` passed in 186 seconds. Solution totals were 783 passed, zero failed, 16 live Azure cases skipped. Required suites passed 4 emulator, 12 SQL acceptance, 53 SQL persistence, 20 SQL tooling and 9 Azurite cases without skips. Cleanup passed. Preflight found the same shared listeners before and after, including the existing Azurite readiness warning.
- 1.3 — `python3 eng/verify.py quick solution` passed 685 offline .NET and 59 Python runner tests with zero failures or skips. This filter excludes service-dependent and live Azure fixtures. Client and package sources are unchanged. Human coverage assessment and archival remain pending.
