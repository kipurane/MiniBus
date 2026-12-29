# Proposal

## Why

The hosted delivery baseline bypasses generated triggers, handler retries and the dispatcher timer. We need repeatable recovery evidence before comparing hosted results.

## What Changes

- Exercise Billing through generated queue and subscription wrappers with SQL and the emulator.
- Verify steady, burst and fault workloads and document the outstanding Azure comparison.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `reference-solution-acceptance-tests` adds pipeline workload coverage.

## Impact

Acceptance project and benchmark documentation only. No runtime or deployment changes.
