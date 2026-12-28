## ADDED Requirements

### Requirement: Session identity follows delivery
The transport SHALL map an explicit session header to SessionId and use the broker session as the authoritative incoming business key.

#### Scenario: Keyed delivery
- **WHEN** a producer sends or publishes with a key or a handler schedules a timeout in a session
- **THEN** direct delivery and stored replay retain that key independently of message identity

#### Scenario: Retry
- **WHEN** delayed retry headers disagree with the received session or the broker supplies no session
- **THEN** the retry mirrors the broker property including absence and drops conflicting metadata

#### Scenario: Exclusive ownership
- **WHEN** one receiver holds a session
- **THEN** another receiver can process an independent key but cannot own the held key until release or expiry

#### Scenario: Settlement loses the session
- **WHEN** completion fails with session lock loss
- **THEN** the error escapes without repeating handler work within the invocation

#### Scenario: Invalid key
- **WHEN** a producer provides a blank key or one longer than 128 characters
- **THEN** preparation fails before claim-check storage or dispatch
- **AND** delayed retry rejects a blank broker key without scheduling a copy

### Requirement: Safe session operations
MiniBus SHALL reject malformed inbound keys before handlers, guard configured session routes and normalize replay properties.

#### Scenario: Invalid received key
- **WHEN** an unprocessed delivery has a blank or oversized session
- **THEN** permanent failure policy applies before business work, while committed duplicates still skip processing

#### Scenario: Session cutover
- **WHEN** a required destination receives a keyless direct, retry or stored operation
- **THEN** dispatch fails before sending, preserving recoverable outbox work

#### Scenario: Recovery
- **WHEN** a supported resubmission carries stale session metadata
- **THEN** the application property mirrors broker identity including absence

#### Scenario: Topology mismatch
- **WHEN** declared session mode differs from listener or broker configuration
- **THEN** startup trigger validation or deployment doctor respectively rejects the mismatch
