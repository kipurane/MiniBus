## Context

The legacy encoder concatenates endpoint, logical ID, sequence, operation kind and type. Pipes in any field make boundaries ambiguous.

## Goals / Non-Goals

Retain stable dispatch IDs without changing producer IDs or rewriting persisted operations.

## Decisions

Retain the legacy encoding for pipe-free fields. For other tuples serialize the ordered fields as a JSON array and use a distinct version prefix on the resulting ID. This keeps the formats disjoint.

## Risks / Trade-offs

Recreating a legacy pipe-containing operation after inbox expiry produces a different ID. Keep inbox entries and reconcile older operations before intentional reprocessing.

## Migration Plan

Deploy consistent writers. Pending rows continue using their stored ID.
