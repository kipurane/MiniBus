## Purpose

Allow Windows developers to invoke shared verification from PowerShell without a Unix environment.

## ADDED Requirements

### Requirement: Native stage execution
The shared runner SHALL support preflight, quick, integration, Aspire, browser, release, audit and full on Windows without Bash or Unix process APIs.

#### Scenario: Paths with spaces
- **WHEN** a checkout or report path contains spaces
- **THEN** command arguments and report destinations retain their boundaries including during template verification

#### Scenario: Integration setup
- **WHEN** local integration starts
- **THEN** it checks the runtime, excludes inherited external targets, and retains existing readiness and ownership checks

#### Scenario: Failed stage
- **WHEN** a command fails during full verification
- **THEN** verification returns failure and does not start later stages

### Requirement: Scoped shutdown
The runner SHALL stop owned subprocess trees on cancellation or timeout and preserve unrelated processes.

#### Scenario: Interrupted isolated command
- **WHEN** an isolated command with descendants is cancelled or times out
- **THEN** owned descendants stop before teardown and the primary failure remains visible even if teardown fails
