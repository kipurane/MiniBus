# Proposal

## Why

Repeated verification can leave stale evidence after a failure. Full runs lack a single record including quick checks. The integration workflow also needs pull request evidence before enforcement.

## What Changes

- Give shared command invocations fresh report directories and a stable entry point.
- Consolidate full results and record quick outcomes and offline exclusions.
- Verify integration on this pull request and require its check on main.

## Capabilities

### New Capabilities

- `verification-run-summary` covers run isolation, aggregation and interrupted verification.

### Modified Capabilities

None.

## Impact

Python verification, optional JSON output, documentation and a GitHub branch rule. Keep live Azure separate.
