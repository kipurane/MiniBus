# Proposal

## Why

Batch timings cannot reveal work left behind when dispatch stops. Operators need independent evidence of backlog growth, recovery and telemetry loss.

## What Changes

- Add opt-in SQL polling with endpoint-scoped gauges and sample freshness.
- Count failed settlements by endpoint and operation only.
- Provide alert rules and dashboard examples including settlement failures and dead letters.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `processing-metrics` gains dispatcher health observations and operator examples.

## Impact

SQL persistence hosts can enable a periodic aggregate query. Existing dispatcher and processing policies stay unchanged.
