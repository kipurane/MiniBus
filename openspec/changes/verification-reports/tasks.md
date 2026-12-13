# Tasks

## 1. Report contract

- [x] 1.1 Document the JSON format and verify atomic output, safe failures and cleanup precedence in offline tests.
- [x] 1.2 Instrument preflight and integration, checking shell blockers, TRX counts, exclusions, missing results and skipped cases with regression tests.
- [x] 1.3 Instrument Aspire, release and audits and check stage outcomes and cancellation with offline tests in PR checks.

## 2. Integration

- [x] 2.1 Review the diff, run available real commands and record report contents, isolation checks and gaps.

## Verification

- **1.1** [Report contract](../../../README.md#verification-reports). All 10 tests in `python3 -B eng/test_verification_report.py` passed. The publication test checked replacement at exit, write failure and primary error preservation. Fixtures injected sensitive diagnostics, test names and process errors and checked the serialized output.
- **1.2** Report tests covered preflight, Docker exit 42, focused exclusions, missing and skipped required cases, partial failures, solution timing, project counts, live skips and independent Compose startup and cleanup errors. All 21 integration runner tests passed. Host preflight exited zero with blocked predictions alongside the existing Billing stack and Functions listeners. The isolated solution command without license acceptance exited 1 with blocked tests and no cleanup required.
- **1.3** Report tests covered Aspire prerequisite rejection, cancellation 143 with failed cleanup, blocked release toolchain with successful cleanup and failed npm audit. All 8 Aspire tests and 3 dependency audit tests passed. The PR solution job runs the new report tests with the integration and Aspire checks. The audit workflow runs the audit tests.
- **2.1** Reviewed the changes and separated solution project totals from required fixtures and live Azure. After the NuGet audit, the serial offline solution run with the repository filter passed 548 tests with zero failures or skips. Replaying its TRX files through the final report collector matched all 16 project totals from VSTest. The filter excluded 75 local cases and 11 live Azure cases. NuGet (7.4s) and npm (2.7s) passed. Under Node 24, `python3 -B eng/verify-release.py` passed in 61.4s including both packs, publish and successful cleanup. Report tests and prerequisite checks were rerun after review.
- No license acceptance was supplied for isolated startup. Both isolated commands reported blocked with exit 1. Shared broker consumers were active, so actual service tests, Aspire seed and container teardown were not exercised. Port 5672 was occupied, precluding the CI-only offline emulator skip test. No live Azure or hosted runs.
