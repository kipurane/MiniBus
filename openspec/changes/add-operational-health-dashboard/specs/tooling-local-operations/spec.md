## ADDED Requirements

### Requirement: Operational health snapshot
The read-only browser and `minibus health --format json` SHALL share timestamped source observations and drill-down identifiers without disclosing raw errors, payloads or credentials.

#### Scenario: Retained SQL work
- **WHEN** endpoints have mixed dispatch states
- **THEN** show per-endpoint outstanding work, last dispatch, retries and quarantine, plus schema-wide incomplete sagas idle at least 24 hours and representative warning records

#### Scenario: Independent telemetry and broker inventory
- **WHEN** processing observations and broker entities are available
- **THEN** show failures and processing retries per endpoint with affected message IDs and queue and subscription active and dead-letter counts with access to targeted peek

#### Scenario: Partial observation
- **WHEN** a provider is absent or fails, a count is unknown or a refresh supersedes a request
- **THEN** distinguish unavailable data from measured zero, retain independent results and show only current responses with their source times
