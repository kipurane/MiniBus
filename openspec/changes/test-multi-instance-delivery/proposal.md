## Why

The local delivery matrix shares a process. It cannot show what survives loss of a worker during processing or dispatch.

## What Changes

Add an isolated correctness run with process barriers, forced exits and reconciliation against SQL Server and the Service Bus emulator.

## Capabilities

### New Capabilities

### Modified Capabilities

- `reference-solution-acceptance-tests`: Require a repeatable cross-process delivery check.

## Impact

Local engineering harness and scaling guide only. No package or hosted Azure changes.
