## ADDED Requirements

### Requirement: Bounded dispatch within a SQL claim
SQL outbox dispatch SHALL default to one operation at a time and allow a positive per-batch maximum covering both transport and status recording.

#### Scenario: Configured limit
- **WHEN** more rows than the configured maximum are ready
- **THEN** independent operations may overlap up to that limit and invalid limits fail before claiming

#### Scenario: Mixed results
- **WHEN** concurrent sends include scheduled work, a failed delivery or a stale claim
- **THEN** each keeps its stored identity and due time, only accepted successes count and a failed batch stops further claims in the drain

#### Scenario: Shutdown or status failure
- **WHEN** the caller cancels or failure recording throws
- **THEN** the dispatcher stops scheduling work, waits for started work and propagates the error, leaving unfinished claims recoverable
