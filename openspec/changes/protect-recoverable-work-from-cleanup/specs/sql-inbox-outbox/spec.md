## MODIFIED Requirements

### Requirement: SQL persistence provides cleanup policies
MiniBus SQL persistence SHALL provide explicit cleanup behavior for old inbox records and outbox records using configured retention windows and batch limits.

#### Scenario: Inbox cleanup removes expired records
- **WHEN** SQL inbox cleanup runs with an inbox retention window
- **THEN** MiniBus removes eligible processed-message records older than the retention cutoff up to the configured cleanup batch limit

#### Scenario: Dispatched outbox cleanup removes expired records
- **WHEN** SQL outbox cleanup runs with a dispatched outbox retention window
- **THEN** MiniBus removes eligible dispatched outbox records older than the retention cutoff up to the configured cleanup batch limit

#### Scenario: Failed outbox cleanup is separately configured
- **WHEN** SQL outbox cleanup runs without a failed outbox retention window
- **THEN** MiniBus does not remove failed or undispatched outbox records solely because they are old

#### Scenario: Outage exceeds failure retention
- **WHEN** a failed retention window is configured and failures age past it
- **THEN** cleanup SHALL preserve every undispatched operation including claims, retries and quarantines
- **AND** preview SHALL count legacy deletion exposure separately for retries, quarantines and other failures

#### Scenario: Preview before maintenance
- **WHEN** the SQL store previews cleanup on large histories
- **THEN** it SHALL report per-table deletion counts capped by the batch size without mutation and zero for disabled windows
- **AND** execution SHALL evaluate current eligibility again

#### Scenario: Replay and scheduling
- **WHEN** maintenance encounters pending work or a future scheduled delivery
- **THEN** it SHALL retain the matching inbox reservation through the replay window and while work is pending or scheduled in the future
- **AND** a dispatched schedule SHALL age from the later of due time and dispatch

#### Scenario: Other persistence lifecycles
- **WHEN** SQL cleanup runs after saga completion or a payload write without a committed message
- **THEN** it SHALL leave saga state and orphaned payloads to their respective owners
