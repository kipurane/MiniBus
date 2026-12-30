## Why

A stopped exporter can leave a valid file showing zero failures indefinitely. Operators following the incident investigation backlog need to spot that gap even when SQL is down.

## What Changes

Flag old processing observations in health JSON and the dashboard. Preserve historical counts and align the cutoff with doctor. Exercise independent source outages and recovery.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `tooling-local-operations` adds a freshness indication to processing health.

## Impact

Tooling Core, CLI, web client and their tests and guides. The export format stays compatible.
