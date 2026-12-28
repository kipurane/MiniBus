## Why

Local in-process settlement timings cannot establish Functions startup or scale-out behavior. The first open scaling milestone needs a repeatable hosted comparison.

## What Changes

Add an opt-in driver and Service Bus triggered worker for a disposable deployment. Measure one bounded case at a time and require downstream settlement evidence. Keep hosted observations separate from emulator results.

## Capabilities

### New Capabilities
- `hosted-delivery-benchmark` compares direct and SQL delivery through Functions.

### Modified Capabilities

## Impact

Engineering tools and documentation only. Operators provide and remove isolated SQL, Service Bus, Storage and Functions resources and collect billing and profiles.
