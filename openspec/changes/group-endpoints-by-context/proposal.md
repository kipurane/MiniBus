# Proposal

## Why

UI-02 lets operators see business ownership across replicas without renaming workers.

## What Changes

Add optional context, description, owner and tags to a logical endpoint. Offer local grouped and flat catalog views, including endpoints with no context.

## Capabilities

### New Capabilities

- `endpoint-contexts` adds business metadata to the offline catalog.

### Modified Capabilities

None.

## Impact

Tooling Core catalog exchange and the local Tooling Web client. No worker, database, broker or authorization changes.
