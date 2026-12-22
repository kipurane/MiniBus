# Proposal

## Why

Operators need to locate stalled work and distinguish an empty backlog from a missing observation across providers.

## What Changes

- Share a timestamped read-only health snapshot between the CLI and browser.
- Allow a host to supply processing counts and affected IDs separately from retained SQL and broker state.

## Capabilities

### Modified Capabilities

- `tooling-local-operations` gains operational health and warning inspection.

## Impact

Tooling Core, SQL, CLI and Web use existing tables and broker inventory. No runtime or schema changes.
