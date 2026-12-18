## Why

An upgrade can pass round-trip tests with today's writer while losing fields in queued messages or persisted state. Frozen examples make those regressions reproducible.

## What Changes

- Exercise earlier JSON and wire names through current consumer, outbox and saga readers.
- Document staged deployment, rollback and explicit migration for incompatible data.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

None. These checks exercise existing stable message identities, SQL inbox/outbox and SQL saga persistence guarantees.

## Impact

Acceptance tests and documentation only. No schema, API or runtime changes.
