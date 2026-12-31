## Why

The processor and public retry scheduler disagree when correlation is blank. Handler header filtering and replay identity also live outside the shared payload preparation code.

## What Changes

Share received correlation and child header policy in Core. Apply the stored outgoing ID during replay preparation. Verify mutable handler operations through both dispatch modes.

## Capabilities

### Modified Capabilities

- `azure-servicebus-transport` — align retry, direct and persisted delivery metadata.

## Impact

Functions, Core and Service Bus change. SQL keeps the same schema and stored payload format. Standalone retry scheduling gains the same correlation fallback as processing.
