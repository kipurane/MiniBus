# Spec Delta

## ADDED Requirements

### Requirement: New outgoing operations isolate delivery metadata
For each send, publish or schedule through the received message context, the adapter SHALL preserve correlation and custom application headers, set causation to the received message ID and leave the received headers intact. It SHALL exclude the parent's message ID, original ID, type, enclosed types, content type, retry counters and limits, exception details and claim-check metadata from the new operation.

#### Scenario: Direct siblings follow a delayed retry
- **WHEN** a retried handler sends two commands, publishes an event and schedules a timeout directly
- **THEN** each operation has a distinct transport ID matching its message ID header and different from both received and original IDs
- **AND** each carries its own type and content metadata with no inherited original ID, retry or exception headers
- **AND** each keeps the correlation ID, application headers and received message ID as causation

#### Scenario: Outbox operations are replayed
- **WHEN** the same operations are captured through the SQL outbox and dispatched repeatedly
- **THEN** each operation uses its own deterministic ID across dispatch attempts
- **AND** receivers can distinguish siblings by inbox identity and recognize a repeated dispatch of the same operation
- **AND** none of the parent's recovery or exception headers are present

#### Scenario: Children of a claim-checked retry carry their own bodies
- **WHEN** processing a claim-checked retry produces inline and offloaded messages through direct dispatch or SQL outbox replay
- **THEN** inline messages have no claim-check headers and offloaded messages reference their own payloads
- **AND** each receiver deserializes the intended child body, including the scheduled timeout

#### Scenario: Recoverability creates a retry copy after a new operation
- **WHEN** a handler requests a new operation and subsequently fails with a delayed retry available
- **THEN** recovery can still use the received headers and body to schedule a copy with its original inbox ID, claim-check reference, correlation, updated retry counters and failure details
