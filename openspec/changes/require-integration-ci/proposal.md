# Proposal

## Why

Pull requests can miss SQL Server, Azurite and emulator regressions while triggering a protected live Azure workflow.

## What Changes

Run the existing required integration suites automatically in GitHub Actions. Reserve live Azure for explicit manual runs.

## Capabilities

No framework behavior changes. This change only affects verification tooling.

## Impact

GitHub Actions, the shared runner and CI setup documentation. Enforcing the job on main requires a separate GitHub rule.
