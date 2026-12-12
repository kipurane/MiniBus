# Tasks

## 1. Emulator prerequisites

- [x] 1.1 Add an offline adapter regression check to CI. Reproduce the failure, then verify every broker case skips and the required verifier rejects the report.
- [x] 1.2 Use compatible execution-time skips, verify selective prerequisites and update both READMEs with tested commands.

## 2. Integration

- [x] 2.1 Verify the runner rejects missing dependencies and run the full serial suite with the Billing stack, checking every required workflow.

## Verification

- **Offline broker.** Blocked outbound port 5672 for the test process on macOS, leaving the Billing stack running. Before the fix, [the adapter check](../../../eng/test_emulator_skips.py) reproduced four `$XunitDynamicSkip$` failures. After the fix, `python3 eng/test_emulator_skips.py` verified successful exit, the offline reason, four named `NotExecuted` results and rejection by the required report verifier. The [documented command](../../../tests/MiniBus.AcceptanceTests/README.md#running-without-the-emulator) showed the reason for each skip on adapter 2.8.2.
- **Selective skips.** Ran the same four [workflows](../../../tests/MiniBus.AcceptanceTests/ServiceBusEmulatorBillingWorkflowTests.cs) against the emulator with one prerequisite changed per run. Blocking port 14333 skipped only SQL outbox drain. An isolated copy probing a nonexistent Inventory queue skipped the two Billing workflows. A sample host marker on a parent process skipped three workflows. The other cases passed each time. These manual checks avoid changing the shared topology or starting competing consumers in CI.
- **Explicit configuration.** A malformed test override produced a format error in `DelayedRetry_OnlyReturnsToFailingSubscriber` with exit code 1 and zero skips.
- **Required runs.** With port 5672 blocked and a one-second readiness limit, `./eng/test-integration.sh` exited 1 before testing. All seven checks in `python3 eng/test_integration_runner.py` passed, including missing, failed and skipped results. With the running Podman stack, `./eng/test-integration.sh --solution` passed 621 tests including all 28 acceptance cases. Only the 11 opt-in live Azure cases skipped. The runner verified all 75 required cases across four emulator, seven SQL acceptance, 40 SQL persistence, 16 SQL tooling and eight Azure Storage tests.
- **CI.** Parsed [verify.yml](../../../.github/workflows/verify.yml) and confirmed the offline check follows the build. The infrastructure-free solution filter still excludes broker cases. [Integration CI](../../../.github/workflows/integration.yml) runs the required command on pull requests, merge groups, main pushes and manual dispatch. The new offline step was exercised locally only.
