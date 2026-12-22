# Proposal

## Why

During a broker outage the failed retention rule can erase the only copy of a retry or quarantined operation. Operators need to see the exposure before running maintenance.

## What Changes

- Preview bounded SQL deletes and count failures exposed by legacy retention.
- **BREAKING** Make failed retention advisory only. Preserve pending work, its inbox reservations and future scheduled deliveries.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `sql-inbox-outbox` protects recoverable work and reports cleanup impact.

## Impact

SQL store, doctor guidance, retention documentation and integration tests. No migration or new deletion service.
