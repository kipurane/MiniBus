## Why

Repeated misses and derived messages make SagaRegistry scan every mapped type and allocate a result on each delivery. The Core performance review measured over a microsecond per lookup at 64 mappings.

## What Changes

- Reuse immutable fallback results within a bounded cache owned by each registration snapshot.
- Test lookup semantics and concurrent registration and compare the existing Release benchmark before and after.

## Capabilities

### Modified Capabilities

- `basic-saga-support` specifies fallback reuse and registration visibility.

## Impact

Only MiniBus.Core registry lookups change. No public API, persistence or processing order changes.
