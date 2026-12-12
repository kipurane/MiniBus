# Tasks

## 1. Pull requests

- [x] 1.1 Add a shared test filter and verify the actual results include Core, Functions and direct acceptance tests while excluding all local service and live cases.
- [x] 1.2 Add read-only jobs for the .NET solution and locked client build. Validate events and steps and run both jobs locally.

## 2. Local verification and planning

- [x] 2.1 Reuse runtime discovery for a serial full-suite command and test selection, failure handling and the healthy Podman path.
- [x] 2.2 Document the commands, correct OpenSpec navigation and update the backlog skill. Check command examples, links and skill contents.

## Verification

- **Test selection.** Clean copies of the working tree restored, built and passed 546 tests with zero skips on SDKs 10.0.405 and 11.0.101. The SDK 10 copy restricted roll-forward to `latestFeature` to exercise the CI major version. The 16 SDK 11 TRX files include 88 Core, 108 Functions and 17 direct acceptance cases. They exclude the 75 local integration cases and all 11 live Azure cases. A deliberate empty selection returned exit code 1 on SDK 10.
- **Workflow.** Parsed [verify.yml](../../../.github/workflows/verify.yml), checked events, read-only permissions, checkout credentials, job independence, cache path and shell syntax. The locked install and TypeScript/Vite build passed on standard Node 24.24.0 and 26.13.1. A bundled macOS runtime rejected the native Rolldown module, so the Node 24 check used the standard distribution. npm reported four high-severity findings. NuGet reported existing Aspire and MessagePack warnings. No dependency versions changed.
- **Runner.** All seven checks in `python3 eng/test_integration_runner.py` passed, including filter generation without a container client, a serial unfiltered command, missing reports and required local skips alongside optional live skips. An unknown shell option exited 2 before setup. `./eng/test-integration.sh --solution` reused the running Podman stack and passed 621 tests with only 11 live Azure skips. It verified all 75 required cases. The original `./eng/test-integration.sh` separately verified the same 75 with zero skips.
- **Guidance.** Checked README links, the scoped OpenSpec status command and the locally installed backlog skill's YAML metadata and planning step. The skill lives outside this repository. It now calls for tests of processing guarantees before reordering steps. Strict OpenSpec validation and whitespace checks passed.

## Workflow follow-up

Confirm the first GitHub-hosted run after publication. No workflow was pushed or made a required check during local verification.
