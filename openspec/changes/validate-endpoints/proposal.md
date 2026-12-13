# Proposal

## Why

A missing consumer can silently complete a command. Invalid retry destinations and outdated SQL schemas can surface only after processing has begun.

## What Changes

- Offer opt-in Functions host validation of declared inputs against the final service provider.
- Check SQL compatibility without applying migrations and require a known owner for durable dispatch.

## Capabilities

### New Capabilities

### Modified Capabilities

- `azure-functions-adapter` checks endpoint configuration before consumers start.
- `sql-inbox-outbox` checks deployed schema compatibility for enabled features.

## Impact

Functions, Core persistence contracts, SQL registration, sample configuration, tests and documentation. Existing applications retain their processing behavior.
