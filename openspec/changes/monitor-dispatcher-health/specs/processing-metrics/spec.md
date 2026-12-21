## ADDED Requirements

### Requirement: Independent SQL dispatcher observations
MiniBus SHALL support host-scheduled, read-only SQL health gauges with bounded configuration labels.

#### Scenario: Mixed work
- **WHEN** a listener samples an endpoint
- **THEN** it sees active backlog, oldest eligible age, expired claims, outstanding retries, quarantine, latest retained success and observation time for that exact scope

#### Scenario: Empty scope
- **WHEN** the scope has no rows
- **THEN** counts and age are zero, success is unknown and observation time advances

#### Scenario: Collection unavailable
- **WHEN** sampling fails or is cancelled
- **THEN** the caller observes the failure and no fresh SQL observation is published

#### Scenario: Disabled metrics
- **WHEN** no health instrument is enabled
- **THEN** sampling does no database work

### Requirement: Operational monitoring examples
MiniBus SHALL document configurable alerts and dashboards for dispatcher and processing health.

#### Scenario: Incident triage
- **WHEN** an operator configures the examples
- **THEN** they can distinguish backlog growth, stalls, settlement failures, dead-letter growth and absent or stale observations

### Requirement: Bounded settlement failures
MiniBus SHALL count failed processor-owned settlements using only configured endpoint and settlement operation.

#### Scenario: Settlement fails
- **WHEN** completion or dead-letter settlement fails
- **THEN** one failure is counted without message type or error data and the failure still propagates

#### Scenario: No failed settlement
- **WHEN** settlement succeeds, is caller-owned or an audit fails before settlement
- **THEN** no settlement failure is counted
