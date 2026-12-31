## Why

A dispatcher can crash after broker acceptance. Operators need to reconcile a quarantined operation before risking another payment or notification.

## What Changes

- Add a local read-only duplicate risk panel using stored identity, receiver inboxes and optional operator-supplied evidence.
- Keep shared access closed and recovery separate.

## Capabilities

### New Capabilities

- `quarantine-risk` — separate acceptance, processing and effects for one operation.

### Modified Capabilities

None.

## Impact

Tooling Core, SQL reader, Web API and React client. No schema, dispatcher or privilege changes.
