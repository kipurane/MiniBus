# Design

## Context

The receiver session reserves an inbox key. The outbox schema requires an incoming ID but has no foreign key to the inbox.

## Goals / Non-Goals

Support multiple operations per caller transaction. Keep receiver deduplication, transaction lifecycle and dispatcher policies intact. Request idempotency remains application-owned.

## Decisions

Register a stateless SQL writer taking a transaction and one existing outbox operation per call. Derive the connection from the transaction. Share the parameterized insert and configured serialization with the receiver. Store a producer-prefixed GUID as the source marker and outgoing ID, distinct from receiver hashes. A nullable source column would require schema and tooling upgrades. Polling observes committed rows without requiring commit callbacks.

## Risks / Trade-offs

Retries of a stored row retain its ID. A new enqueue creates a new ID, so a caller must deduplicate repeated requests. Roll back on failure. Offloaded payloads can outlive SQL rollback.
