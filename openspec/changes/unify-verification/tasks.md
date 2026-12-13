# Tasks

## 1. Shared command

- [x] 1.1 Implement and document all modes and test routing, reports, live exclusion, invalid input and failure propagation.
- [x] 1.2 Switch workflow jobs to the shared command and verify CI selections including RID and emulator checks.

## 2. Verification

- [x] 2.1 Review the diff, run available real modes and record outcomes and gaps alongside existing services.

## Verification

- **1.1** All seven tests in `python3 -B eng/test_verify.py` passed. They check full ordering, child environments and report paths, CI subsets, conflicting flags, an empty offline filter, early termination, child exit 42 and waiting for cleanup after termination. The [command reference](../../../README.md#verification-command) documents prerequisites and live opt-in.
- **1.2** Parsed all three changed workflows with Ruby YAML and reviewed the six jobs. The solution job still checks emulator skips after building, the client uses the locked install and the audit matrix forwards the RID. Integration retains the license guard and unconditional cleanup. The separate manual Azure workflow is unchanged. The three offline audit policy tests passed. No hosted run. The adapter skip test requires an offline broker and port 5672 was occupied locally.
- **2.1** Reviewed the command, tests, workflow diff and documentation. With license acceptance for this run, Node 24 and a temporary JSON report path, `python3 eng/verify.py full` exited zero. Six distinct reports were inspected. Preflight reported shared listeners blocked as expected. Quick passed 46 Python checks, 548 .NET tests with zero skips and the locked client build. Isolated integration (87.9s) passed all 75 required cases with zero skips across emulator (4), SQL acceptance (7), SQL persistence (40), SQL tooling (16) and Azurite (8). Live Azure was excluded.
- Aspire (73.4s) seeded Billing once and passed the workflow. Both isolated cleanup reports passed. Podman showed no matching containers or networks afterward and preflight confirmed the original Billing, Inventory, Dispatcher and service listeners. Release (36.9s) passed including cleanup. NuGet on macOS ARM64 (1.0s) and npm (0.5s) passed.
