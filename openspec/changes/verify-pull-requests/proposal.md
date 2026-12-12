# Proposal

## Why

The pull-request workflows exercise local services and the SQL package consumer. They miss Core, Functions, direct delivery and the client build. The last recovery change exposed a duplicate-processing regression during review.

## What Changes

- Restore and build the solution, run infrastructure-free tests and build the client with locked dependencies on pull requests without secrets.
- Reuse the local integration setup for a serial full solution command.
- Correct the agent command pointers and check processing guarantees before changing pipeline order.

## Capabilities

Verification tooling and development guidance only. Framework behavior is unchanged.

## Impact

GitHub Actions, local test commands, instructions and documentation. Hosted execution and branch rules remain separate.
