# Proposal

## Why

Concurrent deliveries can fail during the first use of a shared saga invoker. In-memory persistence can also accept conflicting writes from the same version.

## What Changes

- Allow simultaneous first calls for distinct correlations to proceed safely.
- Make competing creates and versioned updates atomic in memory and report conflicts through the existing persistence exception.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `basic-saga-support` gains concurrent invocation and in-memory conflict guarantees.

## Impact

MiniBus.Core, its tests and saga documentation change. Public signatures, SQL storage and retry policies stay unchanged.
