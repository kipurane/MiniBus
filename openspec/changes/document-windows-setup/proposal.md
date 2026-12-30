# Proposal

## Why

Windows developers have a native verification runner but must translate Unix sample commands and piece together prerequisites.

## What Changes

- Default Windows verification and the interactive AppHost to Podman while preserving explicit Docker selections.
- Give PowerShell users a path from tool installation and checkout through offline checks, isolated tests and interactive Aspire startup.
- Link the guide from the sample and project site. Track clean Windows evidence separately.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

`aspire-local-orchestration` gains a Windows runtime selection requirement for local launch and verification.

## Impact

Windows developers using Docker must select it explicitly. CI already selects Docker for service integration. No package or cloud changes.
