## Why

Independent deliveries might save receive calls, but waiting behind another handler consumes the remaining lock. Operators need evidence before choosing a batch size.

## What Changes

Compare sequential processing of single and grouped receives in the local emulator. Include a transient fault, exhausted retries, lock headroom and per-item settlement. Publish the decision and reproduction steps.

## Capabilities

### New Capabilities

- `batch-receive-evaluation` provides a repeatable comparison for independent deliveries.

### Modified Capabilities

None.

## Impact

Acceptance tests, local emulator topology and scaling guidance only. Existing Functions triggers and package APIs stay unchanged.
