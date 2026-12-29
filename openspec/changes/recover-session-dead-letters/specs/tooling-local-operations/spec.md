## ADDED Requirements

### Requirement: Session-aware dead-letter recovery
The authorized single-delivery action SHALL respect destination session requirements and retain its per-delivery journal guarantees.

#### Scenario: Keyed replay
- **WHEN** a confirmed delivery has a valid broker session and the source queue or dedicated retry queue requires sessions
- **THEN** replay preserves the broker key in both session fields and the original inbox identity, even with conflicting application metadata

#### Scenario: Invalid key
- **WHEN** a session-required destination would receive a missing, blank or oversized broker key
- **THEN** recovery refuses before journaling, sending or completing even with a valid application key

#### Scenario: Competing consumers and restart
- **WHEN** consumers contend for the same delivery or its DLQ lock is lost after send acknowledgement
- **THEN** a shared journal prevents a second send and permits settlement after reacquisition
- **AND** an uncertain send blocks automatic replay and completion
