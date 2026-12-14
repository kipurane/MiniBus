# Proposal

## Why

Workers sharing a table can consume attempts on messages they cannot route. A healthy row may reach quarantine before its intended dispatcher sees it.

## What Changes

- Allow SQL workers to claim by producing endpoint.
- Keep table-wide dispatch as the default and document how to switch safely.

## Capabilities

### Modified Capabilities

- `sql-inbox-outbox` gains optional endpoint filtering for claims.

## Impact

The SQL package uses the existing EndpointName column. No schema or transport changes are required.
