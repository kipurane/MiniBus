## Purpose

Inventory workers can share durable invoice reservations across restarts during the scaling trial.

## ADDED Requirements

### Requirement: Durable Inventory reservations
Inventory SHALL optionally commit one SQL reservation per ordinal invoice ID before completion and reject changes to the first reservation.

#### Scenario: Concurrent deliveries
- **WHEN** two workers process identical details under different message IDs
- **THEN** both complete and exactly one row exists

#### Scenario: Interrupted completion
- **WHEN** settlement fails after insertion and a fresh worker processes the same message
- **THEN** the committed reservation survives and redelivery completes without another insertion

#### Scenario: Conflicting details
- **WHEN** customer, SKU or quantity differs for an existing invoice
- **THEN** recoverability dead-letters the conflict and preserves the original details

#### Scenario: Other modes
- **WHEN** SQL reservations are disabled
- **THEN** ordinary deliveries still append locally and showcase sessions retain their own persistence
- **AND** simultaneous showcase and durable configuration is rejected

#### Scenario: Isolated verification
- **WHEN** the developer environment supplies Inventory SQL settings
- **THEN** isolated Aspire and showcase launches exclude both settings
