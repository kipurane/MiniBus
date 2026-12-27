## Context

SagaInvoker reads definitions by runtime type. Register already publishes an immutable mapping snapshot via Volatile.Write.

## Goals / Non-Goals

Reduce repeated fallback work without changing correlation, invocation, persistence or exact lookups.

## Decisions

Keep the exact dictionary first. Give each populated snapshot a concurrent dictionary for lock-free warm reads. Serialize insertions and clear at 64 entries to bound retention without per-hit eviction bookkeeping. Compute outside the lock and double-check on insertion. Old readers can only populate their own snapshot. Bypass caching for the shared empty state.

## Risks / Trade-offs

Concurrent cold readers can repeat scans. More than 64 active types may cause frequent clears. Measure warm lookups separately from end-to-end processing. Removing the cache restores the previous scan path without migration.
