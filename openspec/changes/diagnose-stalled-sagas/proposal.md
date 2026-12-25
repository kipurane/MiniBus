# Proposal

## Why

The health count uses a single idle threshold. An operator investigating one correlation needs each workflow's deadlines and the evidence surrounding a stall.

## What Changes

- Diagnose a correlation using bounded SQL metadata, per-type limits and optional redacted application observations.
- Show gaps and completed work explicitly in a read-only JSON report.

## Capabilities

### Modified Capabilities

- `tooling-local-operations` adds saga diagnosis.

## Impact

Tooling Core and CLI, tests and CLI documentation. Existing health and SQL contracts stay unchanged.
