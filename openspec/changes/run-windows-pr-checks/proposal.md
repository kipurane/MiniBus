# Proposal

## Why

Ubuntu checks miss Windows path and build regressions. Contributors need a Windows result before merging.

## What Changes

- Run solution restore, build and offline .NET tests on a hosted Windows worker.
- Share the offline selection with Ubuntu and document the narrower command.

## Capabilities

### New Capabilities

- `windows-solution-checks` covers the Windows pull request job.

### Modified Capabilities

None.

## Impact

GitHub Actions uses additional Windows minutes. The verification CLI gains one selection. Existing jobs and branch rules stay unchanged.
