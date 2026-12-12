# Tasks

## 1. Shared verification

- [x] 1.1 Support Docker alongside Podman and test Docker readiness, startup and failure paths.
- [x] 1.2 Add the automatic integration job, isolate live Azure and validate workflow definitions.
- [x] 1.3 Document rollout and verify the shared command against local infrastructure.

## Workflow follow-up

The requested scope ends at local verification. After publication, verify the hosted job on GitHub before making the check required on main.

## Verification

- All five checks in `python3 eng/test_integration_runner.py` passed. They cover simulated Docker startup, timestamps, ports, daemon failure, readiness timeout, license gating and absent, partial, skipped or failed test reports.
- Parsed both workflow files locally and checked the event lists, read-only permissions, absence of secret references in the integration job, required step and cleanup. Bash syntax checks passed for the script and workflow commands. Running the integration step with missing acceptance returned exit code 1. The repository variable was set and verified with approval.
- `./eng/test-integration.sh` reused the Podman stack and passed 74 tests without skips. The runner verified four broker cases, seven SQL acceptance cases, 39 SQL persistence cases, 16 SQL tooling cases and eight Azure Storage cases.
- Docker was unavailable locally. Hosted Docker execution and merge enforcement remain unverified. No workflow was published and no branch rules changed.
