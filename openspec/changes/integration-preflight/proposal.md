## Why

Developers need to know whether a running local stack can be reused before launching integration tests or Aspire. Both workflows bind the same infrastructure ports.

## What Changes

- Add a read-only preflight report with per-suite predictions, ownership checks and recovery guidance.
- Cover missing prerequisites and conflicting listeners without requiring infrastructure in CI.

## Capabilities

### New Capabilities

None. This change only affects repository verification tooling.

### Modified Capabilities

None. The acceptance fixtures and Aspire orchestration retain their existing behavior.

## Impact

The integration scripts, offline regression checks and local setup instructions change. No package or service changes are needed.
