# Proposal

## Why

Dispatchers with different routes can claim each other's rows in a shared table. A healthy operation can exhaust retries on a worker that cannot deliver it.

## What Changes

- Allow a dispatcher to claim operations for one producing endpoint.
- Preserve table-wide dispatch by default.

## Capabilities

### New Capabilities

### Modified Capabilities

- `sql-inbox-outbox` gains optional endpoint filtering for claims.

## Impact

SQL persistence options, built-in store, SQL Server coverage and deployment documentation. The existing schema records the endpoint.
