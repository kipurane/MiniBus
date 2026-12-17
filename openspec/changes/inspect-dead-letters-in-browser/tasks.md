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

## 3. Follow-ups

- [x] 3.1 Abort obsolete browser reads and test cancellation, independent requests and late responses.
- [x] 3.2 Automate packaged browser verification with missing settings and a populated emulator DLQ. Check bounded repeat peeks, matching, metadata, independent receipt and owned cleanup.
- [x] 3.3 Integrate the command into pull request checks, document prerequisites and record local verification and PR #15 results.

### Follow-up verification

- 3.1 — Before implementation five React tests failed because fetch received no signal. With useLatestRequest and RecordList cleanup, `npm test` passed all nine. “aborts only obsolete reads” checked list navigation, independent reads, repeat peeks, target and limit edits, timeline replacement, pending state and unmount. Existing reversed-response tests still deliver late successes and failures despite abort. `npm run build` passed TypeScript and Vite.
- 3.2 — `eng/verify_browser.py` extracts the assembly and static assets from the pack. BrowserSmoke.InspectAsync drove Chrome against Kestrel with settings missing and enabled. A queue containing Order and order showed only the exact match, the same first row at limits 1, 1 and 2, the five allowed fields and no private values. VerifyReceiptAsync received both original messages with their bodies before host shutdown. In separate real subprocess runs a disposable bundle with the match label changed and a SIGTERM after queue creation each exited 1. The intact bundle exited 0. Each run confirmed deletion with QueueExistsAsync. `python3 eng/test_verify.py` passed 13 tests including a missing management endpoint and workspace cleanup after failure.

- 3.3 — The [integration workflow](../../../.github/workflows/integration.yml) runs the [documented command](../../../README.md#packaged-browser-check) after the local suites and before teardown. Local `python3 eng/verify.py browser` passed all three stages and workspace cleanup in 10.75s alongside existing sample consumers. Preflight still found the emulator and sample hosts afterward. `python3 eng/verify.py quick` passed 56 runner tests, 621 offline .NET tests and 9 React tests with no failures or skips. It excluded SQL Server, Azurite, emulator and live Azure integration fixtures. Active consumers, an Azurite mapping issue and no isolated startup license acceptance prevented a local full integration run. `python3 eng/verify.py release` passed clean and incremental packs (41.63s and 4.97s), consumers, publish, lockfile rejection and cleanup. Hosted evidence for the original feature follows.

### Hosted verification for PR #15

The original tasks 1.1–2.3 shipped in [PR #15](https://github.com/kipurane/MiniBus/pull/15) at `dae51efdd27100e5486ae991fa98091e094a0159`. [Build and release](https://github.com/kipurane/MiniBus/actions/runs/50012662387), [integration](https://github.com/kipurane/MiniBus/actions/runs/50012662454), [SQL consumer](https://github.com/kipurane/MiniBus/actions/runs/50012662435) and [audits](https://github.com/kipurane/MiniBus/actions/runs/50012662392) passed. The macOS audit required a retry after hosted runner capacity prevented assignment. These workflows predate the populated browser check.
