# Proposal

## Why

Removing an inbox reservation before its outgoing rows lets redelivery hit a unique outgoing ID. Collation-dependent searches also mix unrelated deliveries during investigation.

## What Changes

Keep reservations through the last matching outbox deletion. Match SQL tooling identifiers exactly before limiting lists and timelines.

## Capabilities

### New Capabilities

### Modified Capabilities

- `sql-inbox-outbox` protects replay across cleanup batches.
- `tooling-local-operations` distinguishes SQL message and correlation identities.

## Impact

SQL store, SQL reader, integration tests and operator guidance. No migration or public API change.
