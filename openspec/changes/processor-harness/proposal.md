## Why
Application tests currently have to reconstruct the Functions pipeline fixtures to exercise recovery and saga order.

## What Changes
- Package an in-process harness with explicit delivery, manual time and recording broker boundaries.
- Keep direct unit tests lightweight.

## Capabilities
### Modified Capabilities
- `minibus-testing` gains a separate processor testing package.

## Impact
Core and Functions default to system time and allow processor-driven relative scheduling. No broker or host is required.
