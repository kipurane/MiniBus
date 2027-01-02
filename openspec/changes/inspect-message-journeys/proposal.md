# Proposal

## Why

UI-09 needs a way to connect a SQL timeline to processing and recovery evidence across workers. Dispatch alone cannot establish a reservation.

## What Changes

- Add local, bounded diagnostic report inspection beside a timeline.
- Export a selected Showcase order for comparison before and after recovery.

## Capabilities

### Modified Capabilities

- `tooling-local-operations` adds read-only browser message journeys.

## Impact

Tooling Web client, Showcase presenter, browser checks and operator documentation. No new server reads or recovery permissions.
