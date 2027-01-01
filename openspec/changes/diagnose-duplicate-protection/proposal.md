# Proposal

## Why

A sufficient cleanup interval can mask a disabled inbox. Active Service Bus entities can accept repeated sends. Operators need independent evidence before enabling traffic.

## What Changes

Surface declared per-endpoint inbox use, compare retention with the full recovery horizon and inspect duplicate detection on queues and topics. Explain uncertainty and warnings in doctor output.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` adds duplicate protection diagnostics.

## Impact

CLI deployment JSON, report rows, exit status, tests and operator instructions change. Older manifests remain readable but may produce incomplete evidence. No additional permissions or writes.
