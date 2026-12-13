# Proposal

## Why

Fixed port conflicts can make usable isolated workflows look blocked. Developers also need to know which prerequisites would prevent isolated startup.

## What Changes

- Report shared integration, default Aspire launch and both isolated verification modes separately in one read-only preflight.
- Include mode-specific blockers in console and JSON output.

## Capabilities

### New Capabilities

- `verification-readiness` predicts startup prerequisites for local verification modes.

### Modified Capabilities

None.

## Impact

Local Python probes, regression tests and contributor documentation. Existing verification commands and startup behavior stay unchanged.
