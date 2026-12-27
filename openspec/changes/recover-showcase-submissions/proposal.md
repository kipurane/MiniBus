# Proposal

## Why

A crash between saving a showcase order and sending CreateInvoice leaves the only order slot blocked.

## What Changes

Commit the order and SQL producer send together. Let the existing dispatcher retry the stored identity. Surface submission evidence and protect against repeated placement.

## Capabilities

### New Capabilities

- `interactive-showcase` adds durable submission to the pending interactive showcase capability.

### Modified Capabilities

None.

## Impact

Showcase host, SQL producer dependency, presenter view, smoke tests and instructions. No framework schema change.
