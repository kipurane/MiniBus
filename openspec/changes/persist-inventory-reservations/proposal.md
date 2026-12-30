## Why

Inventory's in-memory list cannot demonstrate one reservation per invoice across workers and restarts in the scaling trial.

## What Changes

- Offer an opt-in SQL reservation table with conflict detection and replay-safe settlement.
- Demonstrate and document isolation from the local and showcase modes.

## Capabilities

### New Capabilities

- `inventory-reservations` covers the durable sample business effect.

### Modified Capabilities

None.

## Impact

Inventory sample, acceptance tests and scaling guide. Applications deploy the table. No framework or transport changes.
