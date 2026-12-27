## ADDED Requirements

### Requirement: Unambiguous handler outbox IDs
SQL SHALL distinguish field boundaries when generating handler outbox IDs.

#### Scenario: Delimiters in fields
- **WHEN** different endpoint and message ID pairs produce identical pipe-joined text
- **THEN** both operations commit with distinct deterministic outgoing IDs that survive replay

#### Scenario: Upgrade compatibility
- **WHEN** a pending legacy operation is claimed or a tuple without pipe characters is regenerated
- **THEN** its prior ID is preserved
