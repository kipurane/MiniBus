# Proposal

## Why

Local instructions duplicate CI commands. A shared entry point keeps test selection and prerequisites consistent as the runners evolve.

## What Changes

- Expose individual verification modes and a serial full run.
- Use the same command in existing CI jobs and keep live Azure execution separate.

## Capabilities

### New Capabilities

- `verification-command` provides local and CI selection and failure handling.

### Modified Capabilities

None.

## Impact

Python tooling, workflows and developer documentation. No runtime package changes.
