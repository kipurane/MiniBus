# Proposal

## Why

Handlers opening their own SQL connections can commit business changes even when MiniBus later rolls back the delivery.

## What Changes

Allow handlers to create enlisted commands through a scoped SQL service. Exercise the Billing workflow under database failure and redelivery.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `sql-inbox-outbox` extends the existing transaction boundary to handler commands.

## Impact

Core exposes an optional session hook. The Functions processor and SQL provider cooperate through it. No schema changes are required.
