## Why

Pipe-delimited fields can map two distinct handler operations to the same outgoing ID and roll back valid work.

## What Changes

Encode ambiguous tuples separately, preserving existing stored IDs and ordinary deterministic generation.

## Capabilities

### New Capabilities

### Modified Capabilities

- `sql-inbox-outbox` — distinguish field boundaries in new handler IDs.

## Impact

SQL session ID creation, compatibility documentation and replay tests. No producer writer or dispatcher change.
