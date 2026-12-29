## ADDED Requirements

### Requirement: Rolling application upgrades
The SQL and emulator acceptance suite SHALL exercise overlapping application revisions and code rollback on shared durable state and document deployment order and rollback blockers.

#### Scenario: Expand and upgrade
- **WHEN** an old worker leaves pending commands and active sagas before a nullable SQL column is added
- **THEN** a new dispatcher delivers the work and both workers concurrently resume distinct original sagas and commit the expected invoice effects

#### Scenario: Roll back with pending work
- **WHEN** the new worker stops after writing an optional command field and leaving pending work
- **THEN** the old dispatcher and worker drain the work on the expanded schema and advance the same sagas
- **AND** redelivery across revisions completes without additional invoice, saga or outbox effects
