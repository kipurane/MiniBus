# Proposal

## Why

Operators currently have to inspect individual DLQ rows to identify repeated failures. Free-form diagnostics can expose sensitive data.

## What Changes

- Summarize a bounded, read-only peek by target, contract and safe reason.
- Show enqueue trends, delivery evidence, sequence samples, optional trace links and troubleshooting guidance in CLI tables and JSON.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `tooling-local-operations` gains a grouped incident report.

## Impact

Tooling Core, Service Bus tooling reader, CLI and tests. Existing peek output stays stable.
