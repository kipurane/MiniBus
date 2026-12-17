# Tasks

## 1. Local web API

- [x] 1.1 Confirm the CLI diagnostics fixes and web stale-response regression checks pass before extending the UI. Document opt-in server settings and test broker-only, SQL-only and combined configurations.
- [x] 1.2 Expose a read-only peek through the shared reader. Test queue and subscription targets, default and boundary limits, invalid requests making no provider call, cancellation and repeated peeks without settlement.
- [x] 1.3 Verify the metadata allowlist, absence of mutating routes and sanitized failures with API tests covering empty, denied, missing and unreachable destinations.

## 2. Timeline comparison

- [x] 2.1 Display the requested sample separately and document its limits. Test matching, missing and unrelated IDs, no results and unavailable sources while keeping SQL usable.
- [x] 2.2 Test reversed successes and failures across target and correlation changes. Verify only the current selection appears and no mutation controls exist.
- [x] 2.3 Run `python3 eng/verify.py quick` and `python3 eng/verify.py release`. Smoke-test the packaged UI with and without broker configuration and record results.

## Verification

- 1.1 — Before extending the UI, `dotnet test tests/MiniBus.Tooling.Cli.Tests --no-restore` passed 55 and `npm test` passed 5. The [Web guide](../../../src/MiniBus.Tooling.Web/README.md#dead-letter-samples) describes opt-in access. DeadLetterEndpointTests.Configuration_RegistersEachReaderIndependently resolved the actual SQL and Service Bus readers for each combination and verified 503 without broker settings.
- 1.2 — DeadLetterEndpointTests exercises the mapped GET through ToolingAccessFilter. Peek_RepeatsOnlyRequestedSampleAndPreservesSequence checked both target forms, limits 1, 20 and 100, a provider returning excess rows, repeated calls and request tokens. InvalidQuery_NeverPeeks covered 11 invalid requests and Peek_PropagatesCancellation verified cancellation. DeadLetterReaderTests.Peek_SelectsDeadLetterSubqueueAndProjectsOnlyOperationalMetadata exercised the SDK receiver double for both targets. AzureServiceBusDeadLetterReader opens and disposes a receiver per call and only calls PeekMessagesAsync.
- 1.3 — The repeated sample test checked the five JSON fields and 64-bit precision. Peek_DistinguishesEmptyFromSanitizedFailures covered empty, denied, missing, unreachable and malformed configuration. MiniBusToolingWebEndpointTests.ApiSurface tests verified GET-only routes and anonymous denial across all nine routes. Focused Web suite passed 39, zero failures or skips.
- 2.1 — App.test.tsx “peeks explicitly” verified one exact match alongside SQL, case differences, absent IDs, unrelated results, empty samples and access failures including suppression of raw error text. “keeps a subscription sample usable” covered unavailable SQL and empty IDs. See the [synthetic comparison](comparison.png).
- 2.2 — The subscription and submitted correlation tests completed successes and failures in reverse order after selection changes. The explicit peek test checked for mutation controls. All 8 React tests passed.
- 2.3 — `python3 eng/verify.py quick` passed 54 runner tests, 621 offline .NET tests, 8 React tests and the TypeScript/Vite build with zero failures or skips. The filter excludes SQL Server, SQL tooling and acceptance, Azurite, emulator and live Azure cases. `python3 eng/verify.py release` passed clean (51.57s) and incremental (4.48s) packs, consumers, asset checks, lockfile rejection, publish and cleanup.
- 2.3 — Extracted the Web NuGet assembly and static assets into a temporary Release host with matching dependencies. Chrome submitted two billing-queue peeks without configuration (503, explicit missing settings) and two with the running local emulator (200, zero rows each). Both hosts and the browser exited. The nonempty comparison used fixtures. No live Azure access or broker writes. Existing sample hosts remained running. Local `./eng/test-integration.sh --isolated --solution` stopped before startup because this run lacked EULA acceptance. Shared preflight reported active consumers and an Azurite mapping issue.

Human coverage review remains pending before archival.
