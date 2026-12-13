## Purpose

Let contributors and CI run the same verification steps with explicit infrastructure boundaries.

## ADDED Requirements

### Requirement: Shared verification selection
One command SHALL offer preflight, quick, integration, Aspire, release, audit and full modes using existing runners and preserving their exit status.

#### Scenario: Quick checks
- **WHEN** quick runs locally
- **THEN** it restores and builds the solution, checks the runners, tests with the existing offline filter and builds the locked client without requiring local services

#### Scenario: CI selection
- **WHEN** jobs select individual checks
- **THEN** solution and client checks can run independently, clean workers can verify emulator skips and NuGet jobs can require their platform RID

#### Scenario: Full run
- **WHEN** all stages succeed
- **THEN** preflight, quick, isolated integration, Aspire, release and both audits run serially with separate report destinations when requested

#### Scenario: Failure or invalid selection
- **WHEN** a stage fails or options conflict
- **THEN** the command exits nonzero without starting subsequent stages

#### Scenario: Live configuration inherited
- **WHEN** any mode runs with ambient live Azure settings
- **THEN** live Azure remains disabled and its connection string is withheld from children
