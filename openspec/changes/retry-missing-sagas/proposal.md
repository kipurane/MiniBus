## Why

An event delivered before its starter can currently complete silently, losing a workflow transition.

## What Changes

- Allow continuing mappings to opt into bounded recovery for missing saga state.
- Keep existing defaults and ignore completed workflows and unmatched timeouts.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `basic-saga-support` gains a per-message missing-state policy.

## Impact

Core correlation and invocation, processor tests and usage guidance. Existing retry budgets and routes apply. No storage migration.
