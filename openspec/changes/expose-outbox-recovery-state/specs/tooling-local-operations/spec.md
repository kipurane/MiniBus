## ADDED Requirements

### Requirement: Inspect outbox recovery
SQL tooling SHALL classify and filter operations before limiting results and expose the same recovery state in CLI and web summaries and details without mutating records.

#### Scenario: Retry and terminal states
- **WHEN** an operator lists or filters outbox operations
- **THEN** dispatched and quarantined rows are distinct from pending rows, future retries are RetryScheduled and retries at or before observation are RetryDue
- **AND** legacy errors without recovery timestamps remain Failed

#### Scenario: Claim ownership
- **WHEN** a claim exists on a nonterminal operation even with an old retry date
- **THEN** the operation is Claimed unless older than the configured lease, when it is ExpiredClaim
- **AND** without a lease expiry is unknown and an ExpiredClaim filter reports unsupported

#### Scenario: Safe diagnostics
- **WHEN** the operator inspects an operation
- **THEN** endpoint, attempts, next retry, quarantine time, claim age and a fixed failure code where applicable are visible without raw exception text
