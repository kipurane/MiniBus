# Tasks

## 1. Local runner

- [x] 1.1 Verify missing runtime, readiness timeout and rejected test reports.
- [x] 1.2 Run SQL, Azurite and all four broker cases with the Billing stack, then verify reuse.
- [x] 1.3 Document invocation, shutdown and skill guidance. Validate the OpenSpec change.

## Verification

- With Podman absent from PATH the script exited before starting any services. All three offline checks in `python3 eng/test_integration_runner.py` passed, covering startup without acceptance, readiness timeout, missing and partial TRX reports, skipped and failed cases and a complete report.
- `ACCEPT_EULA=Y ./eng/test-integration.sh` started the stopped Billing stack on macOS with Podman Compose. All 72 tests passed with no skips. Fresh reports confirmed 4 broker cases including SQL outbox drain, 5 SQL-backed acceptance cases, 39 SQL persistence, 16 SQL tooling and 8 Azure Storage cases. A second readiness check reused the running stack without license flags or restart.
- Checked the [local instructions](../../../README.md#run-local-integration-tests), verified the installed backlog skill references the script, and ran strict OpenSpec validation. The skill is local to this workstation. CI remains unchanged.
- The parallel solution run hit SQL Server memory allocation failures on the 6 GB Podman machine. With the emulator running, `dotnet test MiniBus.sln --no-build -m:1` passed 591 tests including all 26 acceptance cases. Only the 11 opt-in live Azure tests skipped. No filters were applied.
