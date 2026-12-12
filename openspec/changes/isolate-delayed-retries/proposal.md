# Proposal

## Why

Reusing a broker ID can lose a scheduled retry on a duplicate-detecting queue. Republishing a failed event can repeat work at healthy subscriptions. Both break the [production reliability goal](../../backlog.md#production-reliability).

## What Changes

- Give each delayed attempt a repeatable transport ID and retain the original endpoint inbox key.
- **BREAKING** An event consumer must map a delayed retry queue. Never infer this destination from a publish topic.
- Verify duplicate detection and independent subscribers in the emulator and add equivalent opt-in Azure coverage.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `basic-recoverability` preserves the first inbox key across delayed attempts.
- `azure-servicebus-transport` separates retry IDs and routes from ordinary dispatch.
- `live-azure-servicebus-integration-testing` covers scheduled duplicates and subscriber isolation.

## Impact

Affects the Service Bus scheduler and routes, Functions processing, Billing sample, documentation and tests. Applications own queue provisioning and triggers. No SQL migration is required.
