## Why

Concurrent claim-check reads allocate whole message bodies before JSON deserialization. Measure what a streaming reader could save before changing the serializer contract.

## What Changes

- Compare buffered and streamed reads through JSON deserialization on local Azurite.
- Exercise partial reads, retry and retention and document the adoption decision.

## Capabilities

### New Capabilities

### Modified Capabilities

- `azure-storage-persistence` adds a reproducible payload evaluation.

## Impact

Local engineering tooling, storage tests and scaling guidance only. No package or wire changes.
