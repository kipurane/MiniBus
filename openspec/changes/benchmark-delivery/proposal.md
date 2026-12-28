## Why

The existing simulated send timings omit broker settlement and saga contention. Establish a reproducible baseline before tuning dispatch.

## What Changes

- Run an opt-in delivery matrix against disposable SQL Server and Service Bus emulator instances.
- Publish local observations and measurement boundaries.

## Capabilities

### New Capabilities

- `delivery-benchmark` measures delivery and recovery under controlled load.

### Modified Capabilities

None.

## Impact

Developer tooling and documentation only. No package or production default changes.
