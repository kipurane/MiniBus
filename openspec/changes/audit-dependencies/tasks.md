# Tasks

## 1. Audit both graphs

- [x] 1.1 Verify NuGet severity enforcement, feed errors and platform-specific Dashboard coverage.
- [x] 1.2 Report locked npm versions and links, test severity and failure paths, and verify compatible client updates.

## 2. Run continuously

- [x] 2.1 Configure pull request and scheduled checks, verify workflow configuration and document local commands and policy.

## Verification

- **1.1** The native NuGet command passed on macOS ARM64 with Dashboard 13.6.5. A disposable project with Dashboard 13.4.4 returned exit 1 and NU1904 with the version and [critical advisory](https://github.com/advisories/GHSA-4g86-54fm-h9h8). A source without vulnerability data returned exit 1 and NU1905. In a separate .NET 10 checkout the Linux RID assertion rejected the macOS restore. An explicit `-p:NETCoreSdkRuntimeIdentifier=linux-x64` solution restore passed and resolved Aspire.Dashboard.Sdk.linux-x64 13.6.5.
- **1.2** All three tests in `python3 eng/test_audit_dependencies.py` passed with no skips. They check NuGet options, missing platform, restore errors, npm severity, nested versions, cyclic advisory references and registry failures. Replaying the original npm report failed policy and printed links for nanoid 3.3.12, postcss 8.5.15, source-map-js 1.2.1 and vite 8.0.14. After the lockfile refresh the live audit reported zero affected packages. Node 24 npm ci and npm run build passed, updating the tracked bundle. The Release verifier passed including clean (35.52s) and incremental (3.58s) packs, CLI, template, packaged assets, publish and mismatched lockfile rejection.
- **2.1** Parsed the workflow with Ruby YAML and asserted the PR event, Monday schedule, both matrix RIDs and npm command. Reviewed read-only permissions, independent jobs, local commands and severity policy. Hosted GitHub Actions execution remains unverified. Linux package resolution was tested on macOS using the override above.
