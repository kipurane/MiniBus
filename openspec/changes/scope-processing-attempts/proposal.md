# Proposal

## Why

The singleton Functions processor resolves handlers and sagas through the root provider. Scoped state can leak across deliveries or fail scope validation.

## What Changes

- Give each attempt its own async service scope and await cleanup before retry or return.
- Verify isolation and disposal under scope validation.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `azure-functions-adapter` gains per-attempt service lifetimes.

## Impact

Functions processing, adapter tests and registration guidance. Existing processor signatures and singleton registrations remain available.
