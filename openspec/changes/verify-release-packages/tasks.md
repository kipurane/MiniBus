# Tasks

## 1. Locked web builds

- [x] 1.1 Check fresh assets and dependency replacement on repeated pack and publish, plus failure with mismatched inputs.

## 2. Package consumers

- [x] 2.1 Verify Release archives, installed CLI help and a generated project build in isolation.
- [x] 2.2 Add the timed check to CI and run the documented command locally.

## 3. Reproducible checks

- [x] 3.1 Run the package job locally with .NET 10 and Node 24 and verify that a different Node major fails early.
- [x] 3.2 Automate missing, extra and stale archive cases and a real pack with inconsistent npm inputs.
- [ ] 3.3 Verify the hosted Release package consumers job for the revision containing the changes and record its run link.

## Verification

- Before the fix a disposable Release pack produced the new HTML title in wwwroot but retained the old title in staticwebassets/index.html inside the NuGet archive.
- Changing the manifest to require React 18.3.1 with 19.2.6 locked caused dotnet pack to fail at npm ci. A byte comparison confirmed the lockfile stayed unchanged. A separate archive probe accepted fresh assets and rejected stale HTML, missing JavaScript and an extra file.
- The web and template test projects passed 7 and 3 tests respectively with no skips. Bash syntax and workflow YAML checks passed. The read-only package job runs on pull requests, merge groups, main pushes and manual dispatch.
- `CI=true python3 eng/verify-release.py` passed locally on macOS with SDK 11.0.101 and Node 26.13.1. Clean Release pack took 46.74 s and incremental pack took 9.41 s including restore. Both produced the expected 14 packages and matched fresh Vite output. The changed lockfile and publish probes both removed the stale dependency marker. Published HTML contained the publish-specific title.
- The installed CLI returned help. The generated app built and all four restored MiniBus archives matched the clean solution packages byte for byte. Standalone `./eng/verify-templates.sh` also passed. Restore reported existing sample dependency advisories including NU1904 for Aspire.Dashboard.Sdk.osx-arm64.
- After toolchain alignment, `CI=true python3 eng/verify-release.py` passed locally on macOS with .NET 10.0.405 and standalone Node 24.24.0. Clean pack took 26.93 s and incremental pack took 3.66 s. The CLI, generated Function App, asset comparisons, publish and dependency replacement passed. The automated probes rejected all three corrupted archives and a mismatched React manifest without rewriting the lockfile. Node 26.13.1 stopped before pack with the expected version diagnostic.

## Workflow follow-up

[The main run for 95ac759](https://github.com/kipurane/MiniBus/actions/runs/49041580104) ran the solution and client jobs only. Task 3.3 stays open until a hosted Ubuntu run includes the new package job and passes. No workflow was pushed during local verification.
