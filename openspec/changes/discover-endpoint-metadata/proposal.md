## Why

UI-01 needs a topology source that works before telemetry or local infrastructure starts. Workers already declare inputs and routes.

## What Changes

- Capture Functions registration metadata without constructing services.
- Export and group versioned declarations offline and expose a local read through Tooling Web.

## Capabilities

### New Capabilities

- `endpoint-catalog` describes logical endpoints and declaration conflicts.

### Modified Capabilities

None.

## Impact

Core provides neutral declarations, Functions and Service Bus project registrations, Tooling Core handles files and Tooling Web adds a local API. Runtime processing stays unchanged.
