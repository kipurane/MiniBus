# Design

## Context

MiniBus.Processing emits structured state. SQL tooling already exports outgoing identity, parent, timestamps and attempt counts.

## Goals / Non-Goals

Support local incident investigation from explicit snapshots. Leave telemetry collection, live queries and browser access unchanged.

## Decisions

Read bounded JSON Lines and an optional CLI outbox JSON array. Index typed identifiers in Tooling Core, linking causation to message identity. Traverse from one exact seed to include retries even if some fields are absent. Alias application-supplied IDs per result. Only build trace links from validated trace IDs and an operator-supplied base.

## Risks / Trade-offs

Shared IDs can connect multiple branches. Scope exports to a single environment and incident window. Snapshots can omit earlier attempts and later deliveries. Flag gaps and retain aggregate counts.
