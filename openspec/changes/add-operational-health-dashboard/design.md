# Design

## Context

SQL inbox contains successful processing only. Saga rows have no endpoint or business deadline. Transport names can differ from dispatcher scopes.

## Goals / Non-Goals

Show independent observations and representative affected records without inferring topology, changing message state or collecting logs.

## Decisions

Aggregate retained outbox rows per exact endpoint and count active sagas idle for at least 24 hours across the schema. Include one example per warning. Read queues and subscriptions with management settings and keep peek credentials separate. Accept an optional host-exported processing JSON file with observation time and representative message IDs. Preserve timestamps and nulls on both surfaces. Propagate caller cancellation and isolate provider errors.

## Risks / Trade-offs

Full aggregation and inventory can be expensive. Refresh manually. Host exports need atomic replacement and access control. Retention and inactivity are operational hints, not delivery guarantees.
