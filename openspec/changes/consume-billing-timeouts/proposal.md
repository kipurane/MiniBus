# Proposal

## Why

Billing schedules payment deadlines but leaves delivered timeouts in the queue. Open invoices therefore never reach the saga's timeout handler.

## What Changes

- Generate a manual-settlement Billing timeout trigger and route delayed retries to its queue.
- Grant scoped worker access and verify scheduled delivery against isolated SQL state.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `buildable-functionapp-sample` covers the Billing payment timeout lifecycle.

## Impact

Billing worker, Bicep permissions, acceptance tests and deployment guidance change. Existing queued timeouts will start processing on rollout.
