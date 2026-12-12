# Spec Delta

## ADDED Requirements

### Requirement: Emulator acceptance results distinguish optional and required runs
Ordinary test runs SHALL report unavailable local emulator prerequisites as skips for each affected workflow. The required integration command SHALL fail unless every emulator workflow passes.

#### Scenario: Default emulator is offline
- **WHEN** a developer runs the emulator fixture without a connection override and the default endpoint is unreachable
- **THEN** the test runner reports each workflow as skipped with an actionable reason and exits successfully

#### Scenario: A prerequisite affects only some workflows
- **WHEN** the local SQL port or Inventory queue is unavailable or a sample host competes for messages
- **THEN** only workflows requiring that dependency or exclusive access skip with a reason

#### Scenario: Explicit broker configuration is invalid
- **WHEN** a developer supplies a malformed emulator connection string
- **THEN** the affected test fails with a configuration error

#### Scenario: Emulator is ready
- **WHEN** the Billing topology and local dependencies are ready and sample hosts are stopped
- **THEN** the identity, subscriber isolation, Billing dispatch and SQL outbox workflows execute and workflow errors fail the run

#### Scenario: Required broker coverage is unavailable
- **WHEN** readiness times out or any required emulator case is skipped, missing or failed
- **THEN** the integration command used by CI exits unsuccessfully
