# Proposal

## Why

Active Functions consumers can take messages intended for acceptance tests. Fixed service ports also prevent concurrent verification.

## What Changes

- Add opt-in disposable integration services with verified endpoints and scoped cleanup.
- Allow AppHost port overrides while retaining existing defaults.

## Capabilities

### New Capabilities

- `isolated-integration-tests` covers the local runner lifecycle.

### Modified Capabilities

- `aspire-local-orchestration` gains configurable local ports.

## Impact

Updates engineering scripts, Billing Compose, emulator acceptance settings and the sample AppHost. No package API changes.
