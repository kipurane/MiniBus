# Proposal

## Why

Startup checks cannot see deployment drift. Operators need a repeatable check before enabling traffic or diagnosing stranded work.

## What Changes

- Add read-only doctor reports over SQL, Service Bus, claim-check storage, exported settings and processing telemetry.
- Separate permission blocks from failed checks and missing evidence.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `tooling-local-operations` gains deployment checks.

## Impact

Tooling Core, SQL and CLI gain diagnostics. The CLI uses the existing Service Bus SDK dependency and adds the Blob SDK. No runtime or schema changes.
