# Proposal

## Why

Applications need exclusive processing per business key while unrelated orders progress independently.

## What Changes

- Map an explicit session header to the broker and propagate received sessions through handler operations and delayed retry.
- Allow session triggers and verify exclusive ownership on a dedicated emulator queue.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `azure-servicebus-transport` carries session identity across delivery paths.
- `source-generated-function-wrappers` supports optional session listeners.

## Impact

Transport mapping, Functions declarations, emulator topology and deployment guidance change. Core stays SDK independent.
