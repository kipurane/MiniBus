# Proposal

## Why

The hosted comparison needs generated Billing functions. In-process calls miss binding discovery, manual settlement through the worker and real timer scheduling.

## What Changes

- Publish generated queue and subscription functions from the existing sample.
- Exercise the published worker and separate scheduled dispatcher on disposable infrastructure.

## Capabilities

### New Capabilities

### Modified Capabilities

- `buildable-functionapp-sample` gains published generated Billing coverage.

## Impact

Billing sample, local verification and deployment instructions. Azure measurements remain separate.
