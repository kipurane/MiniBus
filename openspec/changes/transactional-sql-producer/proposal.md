# Proposal

## Why

HTTP requests and workers need to persist messages alongside business data. The existing session requires an incoming message and records a processed delivery even when none occurred.

## What Changes

- Allow producers to enqueue a batch in their own SQL transaction without writing an inbox row.
- Reuse the existing dispatcher and verify recovery after an ambiguous send.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `sql-inbox-outbox` gains transactional producer capture.

## Impact

An additive SQL package API uses the existing schema, serializer and polling dispatcher. Receiver configuration stays unchanged.
