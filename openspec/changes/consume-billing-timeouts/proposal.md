# Proposal

## Why

Billing schedules payment deadlines but has no receiver to finish the saga.

## What Changes

- Generate a manual-settlement timeout input and scope worker access for receipt and retries.
- Exercise short scheduled delivery on the emulator with SQL and document deployment.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `buildable-functionapp-sample` covers the Billing timeout round trip.

## Impact

Billing worker, Bicep permissions, acceptance tests and deployment guidance change. Contracts and schema stay compatible.
