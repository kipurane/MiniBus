# Design

## Context

The received context builds a shared header template for direct dispatch and outbox capture. The retry scheduler reads the original headers separately. The transport also accepts explicitly prepared messages and persisted rows.

## Goals / Non-Goals

Isolate child delivery state without changing the public transport contract, retry policy, existing rows or SQL identity algorithm.

## Decisions

- Filter the received context's copied template once, before either dispatch path. Preserve application headers and replace causation. Filtering all transport input would also discard deliberate IDs and stored claim checks.
- Exclude delivery-specific keys and the reserved retry, exception and claim-check header families. Preserve unrelated custom names. Keep the existing per-operation copy so sibling mutations remain isolated.
- Let fresh message preparation assign IDs and select payload storage. SQL replay continues to apply the persisted outgoing ID. Exercise both paths through real serialization and recorded Service Bus messages.

## Risks / Trade-offs

- Consumers relying on leaked original IDs must use correlation and causation for linkage.
- Existing rows can contain stale headers. Rewriting them could corrupt historical data, so this change applies at creation only.
