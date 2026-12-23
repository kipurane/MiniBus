## ADDED Requirements

### Requirement: Restricted SQL quarantine recovery
SQL recovery SHALL require authorized execution, an operator-bound preview, a reason and explicit confirmation for one unchanged quarantined operation. It SHALL preserve dispatch identity and attempt history and atomically audit the outcome.

#### Scenario: Operator releases one repaired operation
- **WHEN** an authorized operator confirms a current preview with a reason
- **THEN** only that row becomes eligible and the audit identifies the operator, time, reason, operation, outgoing ID and outcome

#### Scenario: Invalid or stale recovery
- **WHEN** permission, confirmation, reason or matching preview is missing or the row changed
- **THEN** no row is released and a stale confirmation of a known preview records a conflict

#### Scenario: Audit unavailable
- **WHEN** the recovery audit write fails
- **THEN** the row stays quarantined

#### Scenario: Acceptance precedes a crash
- **WHEN** a send succeeds before a crash, lease recovery fails and an operator later releases quarantine
- **THEN** replay retains the same outgoing ID and operators can correlate repeated acceptance with downstream effects
