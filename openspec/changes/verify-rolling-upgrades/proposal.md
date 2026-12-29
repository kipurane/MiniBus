# Proposal

## Why
Frozen inputs cover reading earlier data but leave rollback and overlapping writers untested.

## What Changes
- Exercise two application revisions sharing an endpoint, SQL schema and emulator queue.
- Document additive deployment and rollback limits.

## Capabilities

### Modified Capabilities
- `reference-solution-acceptance-tests` gains a rolling deployment workflow.

## Impact
Acceptance tests and operator guidance only. Both workers use the current runtime.
