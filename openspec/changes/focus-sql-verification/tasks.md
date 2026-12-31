# Tasks

## 1. Focused verification

- [x] 1.1 Add and document SQL selection, verify routing, isolation, failures, exclusions and cleanup with runner tests and local SQL.
- [x] 1.2 Review identity fixture guidance against PR #88 and check the new command alongside existing services and broader checks.

## Verification

### 1.1 Focused checks

- `ACCEPT_EULA=Y python3 eng/verify.py sql` passed 15 SQL acceptance, 58 persistence and 23 tooling cases on macOS Podman in 51 seconds. Zero failures or skips. The JSON report excluded the emulator, Azurite, other tests and live Azure. SQL-only Compose cleanup passed. Existing Billing, Azurite and SQL containers remained running and no test container or network remained.
- The public command exited 1 for an unmatched filter and for a missing runtime and SDK. Reports showed failed selection and blocked prerequisites respectively. Neither required teardown.
- `test_sql_child_failure_and_cancellation_clean_up_the_same_project` drove the public command with a stand-in Compose executable. Startup failure returned 42 and termination returned 143. Both called down for the project that started. `test_sql_filter_checks_exact_cases_and_reports_exclusions` checked case-insensitive filtering, required pass, missing, failed and skipped TRX cases, and exclusions.

### 1.2 Review guidance

- The identity checklist now asks reviewers to vary identifiers independently, reject near matches and check pagination and inferred relationships. Applied to PR #88, this would expose a message ID reused as its correlation ID and an endpoint filter exercised only through unfiltered paging.
- Independent review followed focused checks and preceded broader verification. A test bypassed environment sanitization and could print inherited settings on failure. The revised test injects controlled targets, calls configuration, checks only SQL readiness on 1433 and avoids dumping the environment. Both reviewers rechecked it. All three SQL runner tests passed with a storage sentinel set.
- `python3 eng/verify.py quick solution` passed 833 offline .NET tests and 96 Python checks in 34 seconds, zero failures or skips. This selection omits the client build, infrastructure fixtures and live Azure.

### 1.1 Filtered rerun

- Initial filtered verification passed but Podman reported absent broker and storage containers at teardown. The dedicated Compose file now extends just the SQL service. With that file, `ACCEPT_EULA=Y python3 eng/verify.py sql --filter Cleanup_` passed all five matching SQL integration cases in 32 seconds, zero failures or skips and successful teardown. The separate infrastructure-free cleanup test ran in quick solution.

### 1.2 Integration compatibility

- `ACCEPT_EULA=Y python3 eng/verify.py integration --isolated` passed all 119 required tests in 140 seconds, zero failures or skips. This includes the 96 SQL cases, 13 broker workflows and 10 Azurite cases. The gate excludes live Azure and other solution tests. Cleanup passed, no disposable containers or networks remained, and all seven original service listeners accepted connections.
- Local runs used macOS and Podman. Native Windows, Docker Compose and hosted CI were not exercised. Human coverage assessment remains pending.
