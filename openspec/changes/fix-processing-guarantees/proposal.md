## Why

Three reproduced processor failures can lose commands, block settlement or change outgoing data.

## What Changes

- Reject unconsumed commands in Functions, preserve saga consumers and duplicate handling.
- Resolve missing correlation consistently for processing and audit.
- Snapshot outgoing SQL payloads at the handler call.

## Capabilities

### New Capabilities

### Modified Capabilities

- `azure-functions-adapter` changes command and correlation handling.
- `sql-inbox-outbox` fixes the lifetime of outgoing data.

## Impact

Functions, Core persistence contracts and SQL serialization. No schema change. Previously ignored commands will fail permanently.
