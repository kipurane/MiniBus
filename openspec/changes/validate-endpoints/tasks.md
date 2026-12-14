## 1. Endpoint validation

- [x] 1.1 Implement and test startup validation for dependencies, consumers, saga-only and ignored inputs.
- [x] 1.2 Verify trigger, retry, identity and dispatch ownership success and failure paths.
- [x] 1.3 Check SQL schemas for enabled features and test an upgrade on SQL Server.

## 2. Delivery

- [x] 2.1 Document the opt-in boundary and exercise sample registration.
- [x] 2.2 Review the diff, validate OpenSpec and record verification results.

## Local verification

- The Functions host tests in `MiniBusProcessorTests.Validation.cs` exercise serializer and handler resolution, scoped dependencies, missing consumers, invalid saga registrations, saga-only commands and ignored events. The invalid-input cases verify that an earlier registered service never starts.
- The same tests cover missing trigger attributes, wrong destinations, a remote retry queue, a dedicated local retry queue, a missing primary mapping and all four hosted/external ownership combinations. A fake schema validator checks the active feature flags without opening a session.
- `SampleHosts_ValidateConfiguredTriggersAndConsumers` starts Billing with a recording sender and Inventory without transport routes. Both use the sample host registration and literal trigger attributes.
- `ValidateSchemaAsync_RequiresRetryUpgradeOnlyForOutboxAndNeverMigrates` uses SQL Server with a custom schema. It checks an inbox and saga configuration, rejects the missing retry columns twice, accepts the upgraded schema and observes cancellation.
- `python3 eng/verify.py release` passed all five checks in 61 seconds with .NET 10.0.405 and Node 24.24.0, including clean and incremental packages, consumer checks, publish and cleanup.
- An initial report path pointed to a directory and stopped before launch. The first isolated solution run passed the 76 required infrastructure cases and cleaned up. A newly added saga factory regression ran against the earlier adapter binary and failed. The final run below supersedes it.
- Pull requests run quick solution checks and release in `verify.yml` and required infrastructure cases in `integration.yml`. Evidence here is local.
- Final `python3 eng/verify.py integration --solution --isolated` passed in 115 seconds with 643 passed, zero failed, 11 live Azure skips and no filtered exclusions or blocked suites. The 125 Functions tests include the saga factory regression. Required cases passed across SQL Server (41), SQL tooling (16), SQL acceptance (7), Azurite (8) and the emulator (4). Cleanup passed in 21 seconds. Preflight confirmed the original Billing services and listeners on 7071–7073 remained available.
- Reviewed the staged changes against the backlog and startup boundaries. Strict OpenSpec validation and whitespace checks passed.
