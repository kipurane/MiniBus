# Proposal

## Why

A lost commit acknowledgement can cause a producer to enqueue the same request twice with different outgoing IDs.

## What Changes

Add optional scoped keys with explicit lifetimes, duplicate results and conflict detection on the caller's transaction.

## Capabilities

### New Capabilities

### Modified Capabilities

- `sql-inbox-outbox` gains keyed producer writes.

## Impact

SQL writer, additive migration, SQL integration tests and producer guidance. Existing unkeyed calls remain independent.
