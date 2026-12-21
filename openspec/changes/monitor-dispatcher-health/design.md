# Design

## Context

A stopped worker emits no batch events. SQL retains claims, retries and dispatch timestamps.

## Goals / Non-Goals

Observe one configured dispatcher scope independently. Leave claims, delivery, settlement and schema unchanged.

## Decisions

Use a host-scheduled async sample so operators control scan cadence and can run it outside the worker. Skip SQL without listeners. Use SQL UTC, exact endpoint matching and dispatcher lease rounding. Record backlog as a gauge so rates across restarts come from the time series. Age measures time since eligibility including retry and lease delays. Publish sample time last to detect stale exports. Use a separate settlement failure counter because operation tags can include untrusted message type headers. Reuse the dead-letter counter for arrivals. Use broker depth for net DLQ growth.

## Risks / Trade-offs

Aggregates scan retained history. Sample conservatively and monitor cost. Cleanup can remove the last success. Use a documented zero sentinel for unknown history. Keep endpoint labels configuration-only.
