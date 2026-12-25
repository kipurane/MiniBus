# Proposal

## Why

Operators cannot tell which processing attempts surround a SQL replay from a SQL snapshot alone.

## What Changes

- Join a local structured processing log with an optional outbox list export in a read-only CLI command.
- Show a chronological workflow, retry evidence, trace links and gaps with sensitive identifiers hidden by default.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` gains offline diagnostic correlation.

## Impact

Tooling Core owns correlation and the CLI reads files. No schema, host, transport or browser changes.
