# Proposal

## Why

Operators need to tell idle workers from stalled endpoints. Developers need to predict release prerequisites and reproduce processor failures without running a broker.

## What Changes

- Query aggregate SQL health for a named producer.
- Report release toolchain readiness independently during preflight.
- Ship an optional Functions processor harness with controllable time, ordered delivery, recording and fault injection.

## Capabilities

### Modified Capabilities

- `sql-inbox-outbox` exposes per-endpoint health.
- `azure-functions-adapter` supports deterministic processor tests.

## Impact

No schema changes. The test package references the adapter. Existing direct handler helpers retain their dependency boundary.
