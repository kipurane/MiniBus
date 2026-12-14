# Tasks

## 1. Dispatcher health

- [x] 1.1 Document and test endpoint aggregates, idle results, cancellation and non-mutating reads against SQL Server.

## 2. Release readiness

- [x] 2.1 Report missing or incompatible tools with sanitized output and test independent release readiness.

## 3. Processor testing

- [x] 3.1 Package and document the harness and test failed settlement, duplicate delivery, transport failure, delayed retry and ordered saga completion.

## 4. Verification

- [x] 4.1 Review the diff and record available solution, runner, packaging and cleanup checks.

## Local verification

- `OutboxHealth_SeparatesEndpointsAndStatesWithoutClaimingWork` passed against SQL Server. It checks an empty result, two producers, a configured lease, active and expired claims, retry and quarantine separation, exclusion of dispatched rows, a repeated read and cancellation.
- `test_release_checks_installed_stable_sdk_and_active_node_independently` covers missing executables, incompatible versions, a preview SDK, side-by-side installation, path suppression and independent integration readiness. Real preflight flagged Node 26 and accepted Node 24 with a stable SDK 10.
- All four `Harness_` tests passed in the Functions adapter suite. They cover completion failure and inbox redelivery, send failure and delayed retry replay, saga start and timeout completion, cancellation and dead-letter recording.
- A fresh .NET 10 console project restored the packed testing package and its three local MiniBus dependencies. All four archives matched the local builds byte for byte. Delivering one envelope twice invoked the handler once and recorded two completions.
- All 54 standard verification runner checks passed. Broader Python discovery passed 57 of 58 checks. The offline-only emulator check could not run with the shared emulator listening on port 5672. The first sandboxed attempt also lacked permission to bind a VSTest socket. The developer stack was left running.
- `python3 eng/verify.py integration --solution --isolated` passed in 227 seconds with 650 passed, zero failed, 11 live Azure skips, no filtered exclusions and no blocked suites. The 78 required cases covered SQL Server (42), SQL tooling (16), SQL acceptance (8), Azurite (8) and the emulator (4). Cleanup passed in 21 seconds. Preflight confirmed the original Billing services and all three Functions listeners remained available.
- `python3 eng/verify.py release` passed all five checks and cleanup in 74 seconds with Node 24 and SDK 10. A temporary Git index included the new files in both package builds. Reviewed the diff for SQL state boundaries, cancellation, clock defaults, failure recording and dependency isolation. Strict OpenSpec validation and whitespace checks passed. These results are local.
