# Proposal

## Why

A completion timeout can run successful handlers twice in one invocation or dead-letter work that already succeeded. Operators can see a completed attempt even when audit or settlement failed.

## What Changes

- Limit immediate and delayed recovery to processing failures. Propagate settlement errors to the Functions host.
- Record audit and settlement separately and defer terminal success diagnostics until the required actions return.
- Explicitly disable automatic completion in generated queue and subscription triggers, the starter template and the sample apps.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `azure-functions-adapter` defines failure propagation and settlement ownership in the adapter and its wrappers.
- `processing-metrics` distinguishes audit writes and settlement operations from terminal attempt results.

## Impact

The adapter, source generator, template and sample apps change together. Existing manual wrappers should check their trigger settings. Public signatures and audit record formats stay compatible. Broker redelivery remains possible.
