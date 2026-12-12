# Tasks

## 1. Processor modes

- [x] 1.1 Reproduce the disabled-inbox defect on SQL Server and test validation through registration and direct construction.
- [x] 1.2 Implement mode selection and verify all combinations with SQL Server, including caller commit, rollback and redelivery. Check handler, transport and row counts.
- [x] 1.3 Document switches, upgrade guidance and transaction boundaries in package guides and changelog. Remove the obsolete workaround.

## 2. Integration

- [x] 2.1 Run the local integration command and solution tests, review the diff and validate the change strictly.

## Verification

### Regression and processor behavior

- Before the fix, both `Tier2_PersistenceModes_MiniBusOwnedTransaction` and `Tier2_PersistenceModes_CallerOwnedTransaction` failed on SQL Server with a duplicate inbox primary key after redelivery with both switches disabled. Registration and direct construction accepted the invalid pair, and the disabled processor resolved the throwing factory.
- After the fix, `AddMiniBusAzureFunctions_RejectsOutboxWithoutInbox` and `Constructor_RejectsOutboxWithoutInbox` passed. Both errors name the switches. `ProcessAsync_DisabledPersistenceNeverResolvesFactoryAfterOptionsChange` confirmed a later options edit cannot change the active mode.
- All three `ProcessAsync_SagaTimeoutSchedulesDirectlyWithoutActiveOutbox` cases passed. Inbox-only used session saga storage with an empty outbox. Both switches off and the default configuration without a factory used standalone saga storage. Each scheduled exactly one timeout directly.
- Both SQL tests passed with all four switch pairs. Each checked handler calls, sends and SQL counts. The default stored one inbox and three outbox rows, inbox-only sent three messages directly, and disabling both repeated all three sends on every delivery with empty tables. Outbox-only failed before processing. The caller rolled back the first valid delivery and committed subsequent transactions, including after duplicate detection. Direct sends survived rollback. The MiniBus-owned path also checked settlement.

### Integration and packaging

- `./eng/test-integration.sh` reused the running Billing stack. All 74 required tests passed with zero skips, including four Service Bus emulator, seven SQL acceptance, 39 SQL persistence, 16 SQL tooling and eight Azurite cases. Current pull request workflows check the SQL package consumer and select live Service Bus tests separately. They do not execute the new SQL acceptance tests.
- `dotnet pack MiniBus.sln -c Release --no-restore -p:UseSharedCompilation=false --disable-build-servers -m:1` passed, including the client build. The Functions and SQL NuGet packages contained byte-identical copies of the updated guides and Release assemblies. The changelog and architecture review link to the supported settings.
- With the local Podman socket and Billing stack, `dotnet test MiniBus.sln --no-restore -m:1 -p:UseSharedCompilation=false` passed 598 tests across 16 projects with zero failures and no filters. All 28 acceptance tests ran. Only the 11 opt-in live Azure tests skipped.
- Review checked both processor entry points, reservation before handling, mode stability across attempts, saga storage selection, SQL transaction ownership and the new artifacts. The SQL matrix disables unrelated saga processing. Separate saga tests verify direct scheduling. Strict OpenSpec validation and `git diff --check` passed.
