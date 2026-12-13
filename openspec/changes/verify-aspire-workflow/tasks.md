# Tasks

## 1. Workflow

- [x] 1.1 Document verification sequencing and isolated launch, then build the AppHost with session resources.
- [x] 1.2 Implement bounded readiness, seed, correlated effects and cleanup with offline regression checks for false positives, timeouts and diagnostics.

## 2. Final verification

- [x] 2.1 Review the implementation and run isolated Aspire alongside the developer stack, verifying cleanup.
- [x] 2.2 Run the isolated solution serially and record final results separately from earlier checks.

## Final verification

- **1.1** Repository guidance now covers configuration tracing, review, serial builds and final evidence. The [sample instructions](../../../samples/MiniBus.Samples.AppHost/README.md#automated-verification) describe prerequisites, checks and shutdown. The command built the actual AppHost before launching it.
- **1.2** All 8 tests in `python3 -B eng/test_verify_aspire.py` and 21 in `python3 -B eng/test_integration_runner.py` passed. Coverage includes matching settings, missing acceptance, unavailable tooling preventing seed, unrelated records, pending operations, timeout, early exit, redaction, cancellation with cleanup failure and scoped container and network checks. The pull request workflow runs both offline files. Hosted Aspire and Docker runs were not exercised.
- **2.1** After review, `ACCEPT_EULA=Y python3 eng/verify_aspire.py` passed in 1m11s on macOS with Podman. The Dashboard, three Functions roots, SQL, Azurite, emulator topology and schema-gated SQL queries were ready before the single seed. Both inbox rows, dispatched event, receipt, Inventory command, scheduled timeout, active saga and reservation for the seeded invoice were observed. The verifier confirmed teardown before the solution run.
- **2.2** The subsequent `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed in 1m41s. The unfiltered run passed 623 tests with 11 opt-in live Azure skips, zero failures and all 75 required local cases verified. Podman showed the original three Billing container IDs with healthy SQL, no verification containers or session networks and preflight found all three original Functions listeners.

## Development observations

- Initial cold startup left the schema missing. Verification now gates schema application on the emulator's SQL-backed topology and follows resource instance IDs. A development SIGTERM returned 143 and the temporary stack was removed. An earlier build showed ASPIRE010 for optional CLI bundle features.
- The initial launch used the manual AppHost project directory. A pre-existing Aspire persistent network disappeared during that launch. The verifier now uses a temporary project directory and session resources. The developer Billing network and running services remained in place. Coexistence with an active persistent Aspire stack has not been tested.
