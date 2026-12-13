## Purpose

Give local developers and CI stable, credential-safe evidence from each verification run.

## ADDED Requirements

### Requirement: Machine-readable verification results
Preflight, integration, Aspire, release and dependency audit commands SHALL support optional versioned JSON with a run outcome, suite outcomes, counts, elapsed durations, sanitized reasons and separate cleanup evidence.

#### Scenario: Focused and solution runs
- **WHEN** integration tests produce TRX
- **THEN** each required fixture reports observed pass, skip and failure counts, focused exclusions are explicit and solution skips remain visible

#### Scenario: Failure or incomplete evidence
- **WHEN** tests fail, required cases skip or disappear, or a command fails
- **THEN** the report preserves available counts, identifies the failure and distinguishes subsequent blocked checks

#### Scenario: Prerequisites
- **WHEN** prerequisites prevent execution
- **THEN** checks report blocked with a safe reason and report-only preflight still exits successfully

#### Scenario: Teardown
- **WHEN** a run ends including handled cancellation or failure
- **THEN** owned cleanup is reported independently including secondary failures, with no cleanup claimed for shared services

#### Scenario: Safe output
- **WHEN** diagnostics or test data contain secrets
- **THEN** JSON uses controlled names and reasons and contains no raw diagnostics, settings or test names
