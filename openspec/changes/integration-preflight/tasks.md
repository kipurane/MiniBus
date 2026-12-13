## 1. Report-only checks

- [x] 1.1 Route preflight around startup and verify missing tools, runtime errors and credential suppression with offline tests.
- [x] 1.2 Predict integration and Aspire readiness and test free, reusable, unready and conflicting ports for both workflows.
- [x] 1.3 Document report semantics and verify the command against the local stack and existing runner.

## Verification

- All 13 tests passed in 0.23 seconds with `python3 eng/test_integration_runner.py`. Both pull request workflows already run this file. The shell check covers missing SDK and Functions tools, suppressed subprocess output and incompatible flags. A simulated Podman timeout checks sanitized failure handling.
- Offline Docker probes cover free ports with and without acceptance, Compose availability, reuse by each owner, unhealthy SQL, missing startup markers, mismatched published ports, an unidentified listener and every fixed AppHost launch port. The tests reject unexpected commands. Existing startup, test selection and report checks passed.
- The [documented command](../../../README.md#run-local-integration-tests) completed in 3.7 seconds on macOS with Podman. It recognized all three Billing containers, reported conflicts on 7071–7073 and marked live Azure skipped. A separate listener check confirmed Functions hosts on all three ports. Left them running and omitted broker tests to avoid competing consumers. Docker and Aspire reuse were simulated. No live Azure checks ran.
- Review identified that the Docker shell entry point requires Compose even with running containers. Added that prediction and covered it in the healthy stack test. Shell syntax and whitespace checks passed.
