# Proposal

## Why

Building the AppHost alone misses configuration and message delivery failures between running services. Developers need proof that one invoice reaches Inventory without disturbing their local stack.

## What Changes

- Launch the real AppHost on disposable endpoints and check readiness before sending one command.
- Follow that command through SQL tooling and Inventory with bounded waits and sanitized failure output.
- Record verification sequencing and evidence guidance in the repository.

## Capabilities

### Modified Capabilities

- `aspire-local-orchestration` gains an isolated end-to-end verification command.

## Impact

The sample AppHost, engineering scripts and development guidance change. Runtime packages and default manual launches retain their current behavior.
