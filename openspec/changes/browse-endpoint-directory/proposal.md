# Proposal

## Why

UI-03 helps operators find a declared endpoint and check recent processing without losing visibility when telemetry is absent.

## What Changes

- Search by endpoint or owner and combine context, tag and processing health filters in both catalog layouts.
- Read optional, windowed activity independently and keep unknown activity distinct from measured zero.

## Capabilities

### New Capabilities

- `endpoint-directory` covers local discovery and observation scope.

### Modified Capabilities

None.

## Impact

Tooling Web adds a local read-only route, optional file and React controls. Catalog and health contracts stay compatible.
