# Proposal

## Why

Operators need to tell whether a failed message belongs to a wider pattern without leaving its timeline.

## What Changes

Show failure groups from the same bounded peek, with representative traces and an independent DLQ count. Preserve existing peek clients.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` adds browser investigation for UI-12.

## Impact

Tooling Web, optional Service Bus runtime properties, React and their tests. No recovery actions.
