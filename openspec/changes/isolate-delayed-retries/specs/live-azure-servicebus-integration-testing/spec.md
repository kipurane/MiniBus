# Spec Delta

## ADDED Requirements

### Requirement: Live tests verify delayed retry delivery and isolation
The opt-in suite SHALL verify delayed retry IDs on duplicate-detecting queues and isolation between subscriptions with bounded receives and temporary entities.

#### Scenario: An attempt is scheduled twice inside the detection window
- **WHEN** a command is delivered and the same retry is scheduled twice on its duplicate-detecting queue
- **THEN** exactly one retry is observed during the test and it carries the original logical ID

#### Scenario: Only one subscription fails
- **WHEN** two matching subscriptions receive an event and only one consumer fails
- **THEN** its endpoint receives the retry on its own queue
- **AND** the healthy subscriber receives no second event
