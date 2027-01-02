# Proposal

## Why

UI-07 lets operators see when an exporter stalls or SQL recovers while watching the Health page.

## What Changes

Offer optional periodic snapshots with bounded delays, pause and resume. Serialize refreshes and discard obsolete responses.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` adds live monitoring to local Health.

## Impact

Only the React client, tests and operator documentation change. Each refresh uses the protected health API and existing provider configuration.
