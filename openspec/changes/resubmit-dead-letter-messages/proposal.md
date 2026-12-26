## Why

Operators can diagnose a failed delivery but replaying a topic would repeat healthy subscribers' work.

## What Changes

- Add an opt-in host action for one previewed DLQ head with a durable recovery journal.
- Keep CLI and browser inspection read-only.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` gains an explicit recovery action outside the inspection surfaces.

## Impact

Tooling Core contracts, Azure Service Bus provider, package guidance and tests. Hosts supply authorization, queue configuration and durable storage.
