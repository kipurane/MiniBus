## 1. Saga diagnosis

- [x] 1.1 Assess type-specific age and inactivity, unknown data and recovery in Tooling Core.
- [x] 1.2 Add bounded CLI diagnosis with related messages, typed observations, privacy controls, gap reporting and safe failures.
- [x] 1.3 Document the incident workflow and verify affected packages and integration.

## Verification

- 1.1 — Filtered `dotnet test` runs for `SagaDiagnosis` passed six Tooling Core cases. `Assess_UsesBothThresholdsAndRejectsClockSkew` checks equality for each limit separately, both exceeded, neither exceeded, absent limits, future updates and reversed timestamps.
- 1.1, 1.2 — `SagaDiagnosis_ReportsStallMessagesAndSubsequentCompletion` passed against disposable SQL Server. The public CLI used a custom schema, returned inbox and outbox metadata without raw IDs, distinguished an unconfigured second type and absent observations, flagged idle alone, then reported completion with no idle flag after a SQL update.
- 1.2 — Nine filtered Tooling CLI cases passed. `SagaDiagnosis_PreservesObservationsWithoutRowsAndScopesEvidence` checks all four observation kinds, exact correlation, aliases and opt-in identifiers, private detail exclusion, missing rows, unavailable outbox and timeline truncation. `SagaDiagnosis_InvalidInputOrSqlFailsSafely` checks invalid limits, null expectations, unexpected fields, unsafe stages and SQL configuration failure without echoing input or emitting a report.
- 1.2 — After review, `SagaDiagnosis_BoundsSagaReadAndReportsPartialEvidence` verified the exact correlation and 100-row request, saga truncation, case-sensitive row filtering and gaps for unmatched rows and observations. `SagaDiagnosis_RejectsBlankSchemaBeforeCreatingReader` verified safe rejection through the public program.
- 1.3 — Reviewed the Tooling CLI README section “Diagnose a stalled saga”. Running the built CLI with the example JSON and deliberately invalid SQL configuration reached the sanitized SQL error with no report. The integration test covers the successful path.
- 1.3 — `python3 eng/verify.py quick` passed 724 .NET, 59 Python and 15 client tests and the build, excluding infrastructure and live Azure. The first release copy omitted untracked sources. After staging, `python3 eng/verify.py release` passed all five checks and cleanup. Both final selections had zero failures or skips.
- 1.3 — `./eng/test-integration.sh --isolated --solution` passed 823, failed zero and skipped 16 opt-in live Azure tests. All 99 required cases ran (4 emulator, 12 acceptance, 53 SQL persistence, 21 SQL tooling and 9 Azurite). Cleanup removed the isolated containers and network. Podman showed the existing three Billing containers still running. Human coverage assessment and archival remain pending.
