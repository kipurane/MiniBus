# Proposal

## Why

Reproducing a SQL regression currently requires configuring Testcontainers by hand or starting unrelated services. Review found test data gaps after broad checks on PR #88.

## What Changes

Add a focused SQL command and sharpen the identity review checklist. Keep broader CI selections unchanged.

## Capabilities

### New Capabilities

### Modified Capabilities

- `verification-command` adds an isolated SQL selection.

## Impact

Local Python verification, documentation and review guidance. No package or schema changes.
