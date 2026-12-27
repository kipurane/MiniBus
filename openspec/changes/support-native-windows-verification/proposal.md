# Proposal

## Why

Windows contributors can run offline .NET checks today, but full verification invokes Bash and assumes Unix process groups.

## What Changes

Route integration and template checks through Python, support Windows tools and cancellation, and exercise the shared runner in Windows CI.

## Capabilities

### New Capabilities

- `native-windows-verification` covers shared verification commands from PowerShell.

### Modified Capabilities

None.

## Impact

Changes engineering scripts, runner tests, Windows CI and verification documentation. No package API changes.
