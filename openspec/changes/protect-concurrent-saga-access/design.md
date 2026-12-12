# Design

## Context

The invoker caches open delegates. In-memory persistence copies writable properties and returns a version with each load. Separate checks and dictionary writes race under concurrent delivery.

## Goals / Non-Goals

Protect shared caches and publish consistent data and version pairs. Handler side effects, distributed coordination and retry scheduling remain outside the store.

## Decisions

Use concurrent delegate lookup with a pure factory and generic static initialization for clone metadata. Publish cloned snapshots with TryAdd and replace them with TryUpdate against the observed snapshot after validating the supplied version. Each replacement increments the version. A failed comparison raises the same stale error as a late write. A global lock around cloning would run application property accessors under the lock and block unrelated keys.

## Risks / Trade-offs

Concurrent callers may construct redundant delegates or clone losing writes. Callers must own their mutable inputs. Optimistic concurrency allows both handlers to run before a conflict surfaces.
