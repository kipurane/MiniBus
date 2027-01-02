# Design

## Context

The catalog identifies replicas by environment and name. SQL and broker readers each target one deployment. Saga rows lack endpoint keys.

## Goals / Non-Goals

Reuse existing queries and optional activity. Keep shared access, recovery and new telemetry sources outside UI-05.

## Decisions

Use encoded hash links and reuse map matching. Snapshot public provider bindings at registration alongside the connections. Require explicit exclusive saga ownership before linking to the Active status search. Check broker ownership across input addresses independent of contract and require a deliberate peek.

## Risks / Trade-offs

Bindings are operator assertions. Incorrect labels can point to unrelated records. Document the trust boundary and default to no links. Existing local query access remains independent of navigation.
