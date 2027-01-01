## ADDED Requirements

### Requirement: Scoped SQL producer keys
The SQL writer SHALL optionally deduplicate an enqueue within the exact outbox, endpoint, business operation and key on the caller's transaction. Unkeyed calls SHALL retain distinct IDs.

#### Scenario: Concurrent identical requests
- **WHEN** another transaction submits the same request before the first commits
- **THEN** after commit only one insert wins and the other returns its outgoing ID as a duplicate

#### Scenario: Rollback
- **WHEN** the caller rolls back a keyed enqueue
- **THEN** both records disappear and another attempt can insert

#### Scenario: Lost commit acknowledgement
- **WHEN** the caller retries a committed request within its lifetime even after outbox removal
- **THEN** the writer returns the original ID without another insert or claim-check upload

#### Scenario: Conflict
- **WHEN** a live key is reused with changed serialized body, message identity, effective headers, kind or scheduled instant
- **THEN** the writer rejects it without replacing the original or completing the transaction

#### Scenario: Independent scopes and expiry
- **WHEN** the endpoint, operation or key differs or the original lifetime has elapsed
- **THEN** a fresh ID can be inserted without altering old outbox rows

#### Scenario: Invalid key
- **WHEN** a scope component is blank or retention is nonpositive
- **THEN** validation fails before writing

#### Scenario: Equivalent SQL identifiers
- **WHEN** differently spelled schema or table names resolve to the same SQL table
- **THEN** the same endpoint, operation and key share one reservation even with empty headers

#### Scenario: Previously captured input
- **WHEN** a producer supplies a handler snapshot with stale headers
- **THEN** the writer rejects it before storing any row

#### Scenario: Concurrent first insert
- **WHEN** the winning transaction has locked an absent key and is uploading the body
- **THEN** a competing transaction waits for the reservation before uploading or inserting
