## Why

UI-13 needs evidence of dispatch progress. Quarantining a row also reduces backlog, so backlog changes alone can mislead operators.

## What Changes

Extend the local Health view with eligible age, expired claims, affected examples and successful dispatches per observation interval.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- tooling-local-operations: Monitor SQL outbox work across local health observations.

## Impact

Additive Tooling Core and SQL observations, optional browser health query parameter and React dashboard. No schema, worker, authorization or recovery changes.
