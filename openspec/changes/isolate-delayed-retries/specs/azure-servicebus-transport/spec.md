# Spec Delta

## ADDED Requirements

### Requirement: Delayed retry transport IDs identify attempts
Service Bus delayed retries SHALL carry a deterministic broker ID and matching MiniBus message ID scoped to the destination queue, original logical ID and delayed attempt number. The copy SHALL preserve message type, body, claim check and correlation.

#### Scenario: An ambiguous schedule is repeated
- **WHEN** the same delayed attempt is scheduled twice with different due times
- **THEN** both copies carry the same transport ID within the broker size limit, distinct from the original

#### Scenario: Another attempt or destination
- **WHEN** the delayed attempt number or target queue changes for the same original
- **THEN** the transport ID changes

### Requirement: Delayed retries target the consuming endpoint
The scheduler SHALL prefer the consumer's explicit retry queue for a message type and MUST NOT fall back to an event topic.

#### Scenario: An event has both publish and retry routes
- **WHEN** a subscribing endpoint retries an event
- **THEN** the copy goes only to its configured queue
- **AND** ordinary publish and schedule operations still use the event topic

#### Scenario: An event lacks a safe route
- **WHEN** a failed event has no retry queue or its retry queue is the mapped topic
- **THEN** scheduling fails before sending or settling the original

#### Scenario: Existing queue routes
- **WHEN** a command or plain scheduled message has no explicit retry queue
- **THEN** the command queue or plain scheduled destination continues to handle its retries
