# Tasks

## 1. Isolation

- [x] 1.1 Document and implement scoped startup, readiness, settings and teardown with runner tests for success, failure and cancellation.
- [x] 1.2 Document AppHost overrides and verify the build and acceptance checks for shared settings.

## 2. Verification

- [x] 2.1 Run isolated solution verification alongside the developer stack and compare resources before and after.

## Verification

- **1.1** All 21 tests in `python3 eng/test_integration_runner.py` passed. The isolated cases check matching loopback settings, disabled live Azure, overlapping project names, remapped topology, EULA and timeout gates, failed startup and tests, interrupt and termination handlers, child group shutdown and cleanup error reporting with and without a primary error. Existing tests cover shared startup, default ownership, required reports and test selection. Both PR workflows run this file. The hosted integration job uses shared Docker Compose. Local runs used Podman on macOS.
- **1.1** A one-second readiness limit failed before test execution and removed the project. During the full solution run, SIGTERM during a second project's startup returned 143 and removed its containers and networks while leaving the first project active. Review added process group termination and preservation of the original failure if teardown also fails.
- **1.2** All six `AspireLocalOrchestrationTests` passed. `LocalPorts_PreserveDefaultsAndRouteOverridesToSharedParameters` exercises the sample settings, partial overrides and invalid ports. `AppHostDefinesStableResourcesAndSharedSettings` checks the three Functions arguments. A separate `dotnet build samples/MiniBus.Samples.AppHost --no-restore -m:1` passed in 5.2 seconds with the existing optional CLI bundle warning ASPIRE010. Transient worker metadata warnings during an overlapping build cleared on this serial run. Aspire workflow startup and seeding remain separate backlog work.
- **2.1** `./eng/test-integration.sh --isolated --solution` with run-specific license acceptance passed in 4m01s with 623 passed, 11 live Azure skips and zero failures. The runner verified all 75 required cases across the emulator (4), SQL acceptance (7), SQL persistence (40), SQL tooling (16) and Azurite (8). No solution filter was applied.
- **2.1** After the process group and per-run SQL password changes, `./eng/test-integration.sh --isolated` passed all 75 selected cases in 1m27s with zero skips. Final Podman inspection showed no test containers or networks, the same three running Billing container IDs and healthy SQL. Preflight recognized all original mappings and active Billing and Inventory listeners. Shared broker tests were intentionally avoided to prevent competing with those hosts.
