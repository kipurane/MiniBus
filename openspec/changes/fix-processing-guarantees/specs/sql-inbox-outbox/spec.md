## ADDED Requirements

### Requirement: Outgoing payload snapshots
SQL-backed processing SHALL capture each payload before its Send, Publish or Schedule call completes.

#### Scenario: Mutation after capture
- **WHEN** a handler changes nested data after each awaited operation
- **THEN** SQL replay preserves each original value including offloaded payloads and schedule metadata
