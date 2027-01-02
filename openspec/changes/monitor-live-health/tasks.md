# Tasks

## 1. Live monitoring

- [x] 1.1 Add bounded controls and cancellation in Health and verify timing, pause, navigation and stale responses with client tests.
- [x] 1.2 Verify stalled exports, independent SQL outages and failed refresh recovery with timed snapshot tests. Document controls in Web and Pages and check the built UI in Chromium.
- [x] 1.3 Run quick and release checks and validate the change.

## Verification

- 1.1 — In Tooling Web, `Health.tsx` schedules a timeout only while live, idle and outside details. `npm test -- src/App.test.tsx` passed 44 tests with no failures or skips after review. “serializes health reads” checks the default, interval choices, changed delay, slow requests, pause, late success, resume and navigation. “keeps the newest health observation” rejects a late failure and checks drill-down targets. “retains live results” checks cancelling manual refresh during monitoring, aborting automatic refresh on inspection, ignoring late data and waiting the full delay after returning.
- 1.2 — The same run passed “tracks a stalled processing export”, which serves timed health responses through mocked fetch. It checks the historical warning alongside newer SQL, fresh processing during SQL unavailability, whole-request failure and automatic recovery. The Web README and docs/index.html describe the controls. After `npm run build`, Chromium displayed the [built Health page](health.png) with synthetic observations at 1250px. At 375px Pause and Resume changed monitoring status with no page overflow. No actual SQL service was interrupted.
- 1.1–1.2 — Standards and spec reviewers rechecked the live snapshot retention fix, drill-down coverage and shared timer cleanup with no remaining findings. Human coverage assessment and archival remain pending.
- 1.3 — `python3 eng/verify.py quick` passed 897 offline .NET tests including Web's SampleExporter_ReportsCoverageThroughDashboard and Health_RechecksProcessingAgeAfterExporterRecovery, 96 runner tests and 44 client tests plus the client build. Zero failures or skips. SQL Server, Azurite, emulator and live Azure cases were filtered out. AppHost emitted ASPIRE010 for the disabled CLI bundle. `python3 eng/verify.py release` passed 5 checks in 46.6 seconds with zero failures or skips and successful cleanup. Strict OpenSpec validation passed. The verification workflow covers quick solution, client and release separately. Hosted results remain unverified.
