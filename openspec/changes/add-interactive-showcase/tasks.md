# Tasks

## 1. Local session

- [x] 1.1 Add and document public loopback emulator recovery configuration. Test separate ports through real preview, send and settlement, rejecting external targets and retaining route and retry safeguards.
- [x] 1.2 Add the opt-in Aspire sample host and presenter session. Test unauthorized and cross-origin writes, secret redaction, external configuration rejection and unchanged default AppHost and Tooling Web behavior.
- [x] 1.3 Add the launcher and document prerequisites, license acceptance, readiness and shutdown. Test failed probes, timeouts, cancellation and ownership cleanup with real subprocesses alongside existing services.

## 2. Live order walkthrough

- [x] 2.1 Add showcase-only schema setup, order submission and durable Inventory reservations. Test distinct order identities, repeated delivery and one reservation per invoice across reloads.
- [x] 2.2 Build the order snapshot and business view. Verify automatic updates against Billing and Inventory evidence, accurate receipt dispatch wording and unavailable sources.
- [x] 2.3 Add expandable technical history and read-only tooling access. Test order selection, refresh, correlation, inbox, outbox, saga and redaction. Document the happy path and capture both views.

## 3. Failure and recovery

- [x] 3.1 Add the outage switch, persisted attempts and matching dead-letter inspection. Test one initial failure plus three retries, no reservation, unaffected Billing and no automatic replay on restoration.
- [x] 3.2 Bind recovery to the authorized presenter and one pending order. Test expired, wrong-order, changed-head, concurrent, outage-active and unconfirmed requests, missing reasons and repeated submissions for zero unintended sends or settlements.
- [x] 3.3 Add preview, confirmation, audit and progress views. Test original identity, distinct transport ID, uncertain sends, settlement interruption and host restart. Verify recovery requires settlement, one reservation and unchanged Billing counts.
- [x] 3.4 Publish a five-minute presenter guide linked from the README. Rehearse both orders, capture failure and recovery screenshots and verify the guidance for unresolved outcomes and clean relaunch.

## 4. End-to-end verification

- [x] 4.1 Automate the documented launch and browser walkthrough against isolated services. Assert each intermediate outcome, inspect the real queue before and after confirmation, compare both orders and verify cleanup and a fresh second launch alongside existing services.
- [x] 4.2 Review the diff and run the applicable shared verification suite including Aspire, isolated integration and release. Record counts, exclusions, blockers and cleanup with fresh report paths.

## Verification

Local checks used the working tree based on `b2bc000`. The [presenter guide](../../../samples/MiniBus.Samples.Showcase/README.md) includes the command for [the automated walkthrough](../../../eng/verify_showcase.py). It ran with Chrome, local Podman, SQL Server, Azurite and the Service Bus emulator. No hosted checks were requested. Human coverage assessment and archival remain pending.

| Task | Evidence and observed result |
| --- | --- |
| 1.1 | `dotnet test tests/MiniBus.Tooling.AzureServiceBus.Tests` passed 36 tests with no failures or skips. `LocalEmulator_RequiresDistinctValidPorts` rejected invalid and identical ports. `ForLocalEmulator` accepts no hostname. The browser exercised separate loopback ports for preview, management checks, send and settlement. `RecoveryClient_DisablesAutomaticRetries` and `Resubmit_RejectsUnsafeRoutesMissingIdentityAndChangedHead` cover the shared provider safeguards. |
| 1.2 | [Browser checks](../../../eng/showcase-browser.cjs) observed 401 for unsigned or missing-token writes and 403 for foreign origins. The login consumed the code file. The result and page excluded the code, anti-forgery token, sample customer, connection keys and raw records. The launcher tests rejected inherited settings and [ShowcaseSmoke](../../../eng/ShowcaseSmoke/Program.cs) rejected non-local SQL. The ordinary Aspire workflow passed after adding the two missing read-only outbox column grants. |
| 1.3 | `python3 eng/test_verify_aspire.py` passed 10 tests covering missing acceptance, failed probes, timeout, cancellation, process ownership and secondary cleanup failure. The browser verifier stopped a real launcher both during readiness and after presentation. No session containers remained. The shared Billing stack stayed up and the existing Functions on 7071 and 7072 returned HTTP 200. |
| 2.1 | The browser observed distinct invoice and seed IDs and one reservation after reload. In the fresh session, ShowcaseSmoke repeated the same reservation through `ShowcaseReservation.RecordAsync` and observed one success row. |
| 2.2 | The automatically updated [business view](happy.png) showed one invoice, one receipt command dispatched and one reservation. Browser checks injected failed reads before and after authentication and during order selection. Cached data remained marked unavailable until a successful read. |
| 2.3 | The same browser test selected the earlier order, reloaded the second, checked correlation and processed inbox, matched outbox rows and active saga, and read the linked Tooling outbox endpoint. The [expanded history](recovered.png) preserves both identities without dumping payloads. |
| 3.1 | [Outage](outage.png) showed four failed Inventory attempts, zero reservations, a matching queue head and one invoice and receipt dispatch. After restoration the browser checked the same sequence, attempts, zero reservations and no recovery intent. The first order was unchanged. |
| 3.2 | The browser checked those same invariants after refused outage, wrong order, stale preview token, blank reason and unconfirmed requests. Concurrent confirmations returned one 200 and one 409. A repeat returned 409. ShowcaseSmoke supplied expired and replaced deliveries to `Workflow.Act` with real SQL and a synthetic receiver and verified no recovery intent. |
| 3.3 | The real emulator delivered the original logical ID with a different transport ID. A single reservation, journal acknowledgement, settlement, empty queue and unchanged Billing rows were observed. `Resubmit_AfterPartialFailureNeverResendsAcrossRestart` injected provider failures. ShowcaseSmoke replayed simulated journal stages against SQL. `check_restart` started two real presenter processes on the same SQL data and synthetic journal. With one reservation both reported the acknowledged send, but only Completed allowed success. No actual broker outage was needed for these interruption tests. |
| 3.4 | Rehearsed the [five-minute script](../../../samples/MiniBus.Samples.Showcase/README.md#presenter-script) and captured [success](happy.png), [failure](outage.png) and [recovery](recovered.png). The launcher preserved the audit directory on shutdown. The restart check verified the unresolved outcome described in the guide. |
| 4.1 | `python3 eng/verify_showcase.py` passed the two-order journey, fresh empty launch, two presenter restarts and cancellation during startup. The launcher confirmed cleanup for all three isolated sessions. Repeated peeks now start at the queue head so refreshing cannot hide an outstanding dead letter. |

### Shared checks for 4.2

- `python3 eng/verify.py full` reported occupied shared ports. Isolated execution remained available. The initial isolated integration run passed all 99 required cases and the ordinary Aspire seed and workflow passed. Both verified cleanup. Release stopped at clean pack because its Git file list excluded the untracked sample project. Audits had not started at that point.
- Rechecked in an isolated source copy with the new files included using a temporary Git index. `python3 eng/verify.py quick` passed 739 .NET, 61 Python and 15 client tests and the client build with no failures or skips. Quick excludes infrastructure and live Azure fixtures. The subsequent release passed all five checks and cleanup. NuGet and npm dependency audits passed. Each report used a fresh path.
- Independent standards and spec reviews identified gaps around queue head changes, premature success, stale browser evidence, isolation and intermediate assertions. Rechecks found the fixes addressed those findings. Hosted CI and live Azure remain separate from this local evidence.
- Final `python3 eng/verify.py integration --isolated --solution` with the emulator receive timeout set to 60 seconds passed 838 tests, failed 0 and skipped 17 opt-in live Azure cases in 140 seconds. All 99 required infrastructure cases ran, covering 4 emulator, 12 SQL acceptance, 53 SQL Server, 21 SQL tooling and 9 Azure Storage tests. Cleanup passed. Existing Billing containers and Functions remained available alongside the isolated run.
