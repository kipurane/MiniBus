# Proposal

## Why

Operators cannot recover a dead letter into a session-required queue even when the broker retained its key.

## What Changes

- Allow the authorized recovery action to replay valid keyed deliveries and reject missing or malformed keys.
- Document ordering and verify contention and restart safety.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `tooling-local-operations` extends the explicit host action introduced by resubmit-dead-letter-messages.

## Impact

Azure Service Bus tooling and operator guidance. CLI and web inspection stay read-only.
