# Proposal

## Why

Windows offline CI cannot demonstrate Docker Desktop isolation. A successful Compose exit alone does not establish that disposable resources disappeared or that shared Billing survived.

## What Changes

Add an opt-in Docker Desktop check around isolated integration. Require a ready shared Billing baseline, check the Linux engine and verify both removal and continuity after teardown. Document the Windows evidence procedure.

## Capabilities

### New Capabilities
- `docker-desktop-verification` verifies isolation alongside shared Billing.

### Modified Capabilities

None.

## Impact

Python verification runner, offline tests and contributor documentation. No runtime package changes.
