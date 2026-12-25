## ADDED Requirements

### Requirement: Read-only saga diagnosis
The CLI SHALL diagnose one correlation using bounded SQL metadata and application-supplied expectations and evidence.

#### Scenario: Assess active and recovered workflows
- **WHEN** an operator diagnoses active sagas
- **THEN** show age and inactivity against exact data-type limits, flag either limit at equality or beyond, mark missing expectations or invalid clocks unknown and distinguish completed work on a subsequent read

#### Scenario: Investigate related activity
- **WHEN** SQL and application observations are available
- **THEN** show exact correlation inbox and outbox message metadata, type-labelled timeout deadlines, concurrency conflicts, missing-saga events and application-redacted stage summaries, even for events without retained saga state
- **AND** omit raw state, arbitrary details and business identifiers by default

#### Scenario: Evidence is incomplete
- **WHEN** rows, observations or timeline sources are missing or results truncated
- **THEN** expose gaps separately from the time assessment

#### Scenario: Unsafe or unavailable inputs
- **WHEN** input is invalid or SQL fails
- **THEN** fail with a sanitized error and no assessment
