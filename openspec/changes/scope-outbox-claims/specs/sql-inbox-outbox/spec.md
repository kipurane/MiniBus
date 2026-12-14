## ADDED Requirements

### Requirement: SQL outbox claims can target a producing endpoint
The built-in SQL outbox store SHALL optionally restrict eligible rows to the configured producing endpoint using SQL endpoint equality before applying the batch limit, taking leases or resolving identities.

#### Scenario: Workers with different routes share a table
- **WHEN** a scoped worker claims one operation and the oldest pending row belongs to another endpoint
- **THEN** it dispatches the eligible local row and leaves the foreign row untouched for its own worker

#### Scenario: Only foreign rows remain
- **WHEN** a scoped worker polls again
- **THEN** it reports an empty batch without consuming foreign attempts

#### Scenario: Central dispatch
- **WHEN** the scope is unset
- **THEN** the store can claim eligible rows from multiple endpoints in one batch

#### Scenario: Invalid scope
- **WHEN** an endpoint filter is blank or exceeds 200 UTF-16 code units
- **THEN** store construction fails before any claim
