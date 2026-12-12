# Proposal

## Why

After lease expiry a second dispatcher can reclaim an operation. The original worker can still release that claim, quarantine the row or record a success on behalf of the second worker.

## What Changes

- **BREAKING** Require the claim's attempt number on SQL store status writes and return whether the update applied.
- Reject stale transport and decode results atomically. Count only accepted successes and identify lost claims in operation metrics.
- Exercise overlapping workers on SQL Server and measure full batches to assess lease renewal.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `sql-inbox-outbox` requires claim ownership when updating dispatch state.
- `processing-metrics` distinguishes lost claims from confirmed dispatches.

## Impact

SQL persistence, custom outbox stores, their direct callers, tests and operator guidance change. The schema, dispatcher entry points, deterministic outgoing IDs and at-least-once delivery remain unchanged.
