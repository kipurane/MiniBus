# Proposal

## Why

Operators cannot tell a delayed retry from a quarantined operation or a stale claim from an active one.

## What Changes

- Expose recovery timing and named statuses in read-only filters, lists and details.
- Allow an explicit dispatcher lease and report unknown expiry without one.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` gains outbox recovery inspection.

## Impact

Tooling Core, SQL, CLI and Web depend on existing schema through 005. Consumers may encounter additional enum values.
