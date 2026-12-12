# Proposal

## Why

Disabling the inbox skips reservation while SQL commit still inserts an inbox row. A duplicate can repeat business effects before failing on a key constraint.

## What Changes

- Preserve the default inbox and outbox and allow inbox-only processing with direct dispatch.
- **BREAKING** Reject outbox-only configuration before processing. Disabling both switches explicitly bypasses the processing session, even with SQL services registered.
- Verify duplicate delivery, direct sends, SQL writes and caller ownership across all four combinations.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `azure-functions-adapter` defines the processor switch combinations and validation boundary.
- `sql-inbox-outbox` specifies SQL effects for owned and caller-supplied transactions.

## Impact

Functions processor registration and execution, SQL acceptance tests and package guides change. Existing SQL schema, low-level session APIs and independent outbox dispatch remain unchanged.
