# Tasks

## 1. Mode readiness

- [x] 1.1 Test active consumers, independent blockers, JSON evidence and safe probe behavior.
- [x] 1.2 Implement per-mode predictions and document how to interpret them.
- [x] 1.3 Verify the runners and check read-only preflight alongside local services.

## Verification

- Two regression tests failed before implementation. In `eng/test_integration_runner.py`, `test_active_consumers_block_shared_tests_but_allow_isolation` now verifies the console and JSON predictions with simulated acceptance and occupied sample ports. The report helper checks both port sets and rejects unexpected subprocesses.
- `test_isolated_modes_explain_only_their_own_blockers` covers missing acceptance, Compose, timeout, Functions and sanitized port failures. `test_aspire_can_use_podman_cli_without_integration_socket` verifies independent runtime connections. The [command table](../../../README.md#run-local-integration-tests) explains the results.
- Local `python3 eng/verify.py quick solution` built successfully in 45 seconds and passed 548 .NET tests and 49 Python checks with zero failures or skips. The filter excluded live Azure and five infrastructure suites covering SQL Server, Azurite and emulator workflows. Integration CI runs the runner tests directly. No hosted results claimed.
- Local `python3 eng/verify.py preflight` exited zero with 6 passed checks, 8 blocked and live Azure excluded. JSON confirmed competing consumers on 7071 and 7072 and only missing license acceptance for each isolated mode. The three Billing services and listeners on 7071–7073 remained available across probes. Temporary sockets closed through the allocator's ExitStack. No services started or required cleanup. Isolated startup was simulated only.
