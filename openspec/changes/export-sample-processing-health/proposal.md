# Proposal

## Why

Operators need fresh retry and failure observations to run doctor against the reference apps. The SQL inbox alone cannot provide these counts.

## What Changes

- Let Billing and Inventory opt into a shared, atomically published local snapshot.
- Document observation limits and verify the existing tooling consumers.

## Capabilities

### New Capabilities

- `sample-processing-health` covers sample host observation and file publication.

### Modified Capabilities

None.

## Impact

Sample workers, tooling tests and documentation only. Existing readers and framework contracts stay unchanged.
