# Design

## Context

The [starter](../../../src/MiniBus.Templates/content/MiniBus.AzureFunctions.ServiceBus/README.md) consumes a command and publishes an event. Billing also consumes events and routes their retries to its own input queue.

## Goals / Non-Goals

Make deployment review repeatable across both examples. Keep namespace administration and credentials with the application team.

## Decisions

- Put the checklist in the generated README so it travels with the project. Compare its rows with the generated trigger and routes in template verification. Testing a second hard-coded list would miss route drift.
- Link a worked Billing and Inventory example for optional features. Adding resource creation at startup would require extra privileges and could change shared subscriptions on every host start.

## Risks / Trade-offs

- A passing build can mask deployment drift. Include a manual comparison with the target environment and show how a missing or misdirected retry queue fails that review.
- The emulator includes test-only entities. Derive the example from the sample routes and triggers and cross-check them against the emulator configuration.
