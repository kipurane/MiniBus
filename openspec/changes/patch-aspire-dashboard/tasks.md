# Tasks

## 1. Patch the sample

- [x] 1.1 Align the SDK and hosting versions at a patched release and run AspireLocalOrchestrationTests.
- [x] 1.2 Restore and build the AppHost on macOS ARM64 and verify the Dashboard version and NuGet audit.

## 2. Verify startup

- [x] 2.1 Smoke-test the Dashboard and reference environment, recording resource readiness and cleanup.

## Verification

- **1.1** `AppHostUsesMatchingAspireVersionsWithPatchedDashboard` failed on 13.4.4. All five AspireLocalOrchestrationTests passed after both references moved to 13.6.5. The isolation test correctly detected the temporary smoke project during an overlapping run. After cleanup, `dotnet test tests/MiniBus.AcceptanceTests --no-build --filter "$(python3 eng/run-integration.py --offline-filter)"` passed all 18 selected tests with zero skips. This uses the PR workflow's filter, excluding SQL-backed and emulator workflows and live Azure checks.
- **1.2** On macOS ARM64, `dotnet build samples/MiniBus.Samples.AppHost` restored and built in 28 seconds with one ASPIRE010 warning about optional CLI bundle features. The assets file resolved Aspire.Dashboard.Sdk.osx-arm64 13.6.5. Before the upgrade, `dotnet package list --project samples/MiniBus.Samples.AppHost --no-restore --include-transitive --vulnerable` reported the critical Dashboard advisory on 13.4.4. After the upgrade NuGet reported no vulnerable packages.
- **2.1** The checked-in AppHost launched 13.6.5 and redirected to Dashboard login. Existing local Azurite and Functions processes occupied the standard ports. With license acceptance for this run, a disposable copy used separate container names, mapped ports and matching connection settings. SQL Server and the emulator reported readiness, Azurite ran and the schema completion gate released the dependent hosts. The Dashboard login page over HTTPS (HTTP/1.1), Functions roots on 8071–8073 and tooling JSON endpoints for inbox, outbox and sagas on 18089 all returned HTTP 200. This checked startup without seeding messages. Removed the copy and smoke containers and verified the three original Billing containers running with SQL healthy.
