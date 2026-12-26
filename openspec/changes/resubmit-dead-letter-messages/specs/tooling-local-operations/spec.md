## MODIFIED Requirements

### Requirement: Tooling Safety Boundaries
MiniBus tooling SHALL document and enforce first-slice safety boundaries for read-only inspection, explicit actions, credentials, and sensitive data.

#### Scenario: Read-only commands do not mutate state
- **WHEN** a developer runs CLI commands that list records or show timelines
- **THEN** MiniBus does not modify inbox, outbox, saga, broker, or runtime state

#### Scenario: Explicit actions are distinguishable
- **WHEN** a developer runs a command that can mutate state, such as bounded outbox drain
- **THEN** the command is clearly modeled and documented as an explicit action rather than read-only inspection

#### Scenario: Sensitive payloads are not dumped by default
- **WHEN** a developer lists or shows operational records
- **THEN** MiniBus does not dump full message bodies, full saga data, or credentials by default

#### Scenario: Deferred unsafe operations are excluded
- **WHEN** a developer uses the first tooling increment
- **THEN** CLI and browser inspection exclude DLQ resubmission, broker replay, destructive broker operations, arbitrary log scraping and live Azure monitor queries

## ADDED Requirements

### Requirement: Explicit dead-letter recovery
Tooling SHALL offer an independently authorized, bounded, audited host action for one failed delivery.

#### Scenario: Confirm one preview
- **WHEN** an authorized actor confirms a fresh preview with a reason
- **THEN** the action checks the locked DLQ head against that preview and records intent before sending and acknowledgement before completing
- **AND** denied, stale, unconfirmed or mismatched requests cannot send or complete

#### Scenario: Recover without fan-out
- **WHEN** the delivery has a stable identity
- **THEN** recovery preserves the payload and original inbox identity with a distinct transport ID and targets the source queue or a dedicated queue for the failed subscription only
- **AND** missing identity or unsafe routing prevents replay

#### Scenario: Partial failure
- **WHEN** a send or settlement fails
- **THEN** durable per-delivery evidence distinguishes uncertainty from acknowledged send and successful completion without exposing the payload
- **AND** retries never automatically resend an uncertain or acknowledged send and may finish settlement after acknowledgement
