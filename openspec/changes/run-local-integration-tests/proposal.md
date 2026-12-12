# Proposal

## Why

Offline filters can leave the broker path untested even on a workstation with Podman installed.

## What Changes

Add one strict local command to check Podman, start or reuse Billing infrastructure and verify SQL Server, Azurite and emulator tests actually ran.

## Capabilities

No framework behavior changes. This is local tooling for the existing test suites.

## Impact

Developer scripts and test instructions. No live Azure access or CI changes.
