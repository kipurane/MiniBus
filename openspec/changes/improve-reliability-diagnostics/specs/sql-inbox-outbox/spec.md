## ADDED Requirements

### Requirement: Operators can inspect endpoint outbox health
The SQL package SHALL return pending count and oldest age, expired claims, retry rows and quarantine count for one endpoint without mutating state or returning payloads.

#### Scenario: Mixed endpoints and states
- **WHEN** a caller queries one producer
- **THEN** only its undispatched rows contribute and quarantine is separate from pending work

#### Scenario: Idle endpoint
- **WHEN** no work remains
- **THEN** counts are zero and the oldest age is absent
