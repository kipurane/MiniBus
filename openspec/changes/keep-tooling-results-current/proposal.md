# Keep browser results current

## Why

A slow SQL response can put inbox rows under Outbox or replace a newer timeline. Two endpoints processing one message also share a React key.

## What Changes

- Clear obsolete rows and details on navigation and ignore superseded results and errors.
- Keep timeline submissions independent of list navigation and distinguish inbox rows by endpoint and message ID.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` defines which browser request owns each result.

## Impact

Tooling Web client and client tests only. SQL and read-only API contracts stay unchanged.
