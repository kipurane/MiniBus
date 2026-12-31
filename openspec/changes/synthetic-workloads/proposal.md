# Proposal

## Why

The Aspire verifier follows one invoice and the local delivery benchmark measures 100 commands per case. Developers need repeatable ways to inspect accumulated operational history and to check that Billing and Inventory still produce the expected effects under sustained traffic.

## What Changes

- P1 — Generate deterministic smoke and demo scenarios with known outcomes, then populate isolated SQL history for Tooling inspection.
- P2 — Drive configurable traffic through the local pipeline, reconcile results and compare performance with a compatible baseline.
- P3 — Exercise saturation, prolonged operation and recovery after controlled disruption.

## Capabilities

### New Capabilities

- `synthetic-workloads` covers reproducible workload generation, isolated execution, correctness checks and local performance reporting.

### Modified Capabilities

None.

## Impact

Add an opt-in runner, tests and documentation under the existing engineering workflow. Reuse sample contracts, SQL scripts, local emulator infrastructure and Tooling readers. Preserve existing seed commands, verification defaults, benchmark cases and public package APIs. No Azure resources are required.
