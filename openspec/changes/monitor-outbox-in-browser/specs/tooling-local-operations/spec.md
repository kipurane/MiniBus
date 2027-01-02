## ADDED Requirements

### Requirement: Browser outbox monitor
Local Health SHALL show timestamped SQL work per exact endpoint, with read-only examples and interval progress.

#### Scenario: Mixed work
- **WHEN** a refresh finds active, retried, dispatched and quarantined operations
- **THEN** show backlog, oldest eligible age accounting for retry and lease, last dispatch, expired claims, retries and quarantine with affected outbox examples
- **AND** keep expiry and any uncertain age unknown without an applicable lease

#### Scenario: Dispatcher stops and resumes
- **WHEN** eligible work waits across observations and a dispatcher subsequently drains it
- **THEN** show no observed progress followed by the retained dispatch count and rate per minute, excluding quarantine

#### Scenario: Insufficient evidence
- **WHEN** a first, missing, reversed, too short or stale SQL interval prevents comparison
- **THEN** omit numeric rates, preserve independent sources and keep shared access restrictions
