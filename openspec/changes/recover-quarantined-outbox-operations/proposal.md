## Why

Operators who have repaired a dispatch failure need a safe way to release one quarantine without losing identity or overwriting another worker's changes.

## What Changes

- Provide an optional SQL Server procedure for restricted preview and confirmed, audited recovery.
- Document and test reconciliation after ambiguous broker acceptance.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `sql-inbox-outbox` gains single-operation recovery.

## Impact

DBAs opt in per outbox. Tooling stays read-only and existing dispatchers need no upgrade.
