# Proposal

## Why

Temporary TRX files disappear and console output mixes test failures with missing prerequisites and teardown errors. Consumers need durable evidence for the next verification workflow.

## What Changes

Allow callers to request a JSON report from preflight, integration, Aspire, release and dependency audit scripts. Preserve existing exit and resource ownership rules.

## Capabilities

### New Capabilities

- `verification-reports` records outcomes, counts, timing and cleanup without copying sensitive output.

### Modified Capabilities

None.

## Impact

Python verification helpers, integration shell entry point, offline PR tests and documentation. No runtime package changes or unified command.
