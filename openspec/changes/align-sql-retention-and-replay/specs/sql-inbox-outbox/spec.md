## ADDED Requirements

### Requirement: Replay protection across cleanup batches
SQL inbox cleanup and preview SHALL exclude an expired reservation while any outbox row matches its exact endpoint and incoming ID.

#### Scenario: Retained dispatch
- **WHEN** dispatched retention is longer or disabled
- **THEN** redelivery remains a duplicate while matching rows survive

#### Scenario: Interrupted or partial deletion
- **WHEN** the outbox delete fails or removes only some siblings
- **THEN** the reservation survives and a subsequent pass may remove it only after the last row is gone
- **AND** redelivery after removal can commit the same deterministic outgoing IDs
