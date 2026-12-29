# Proposal

## Why

Billing can silently lose payment saga state on restart or route a timeout to another replica when SQL is disabled.

## What Changes

Check hosted Billing configuration at registration, compare sample settings with the scaling guide and separate trial budgets from measured limits.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `buildable-functionapp-sample` requires shared state for hosted Billing.

## Impact

Hosted Billing deployments must configure SQL. Local direct mode and Inventory remain available. Hosted capacity evidence depends on benchmark-hosted-delivery task 1.3.
