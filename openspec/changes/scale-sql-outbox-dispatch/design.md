# Design

## Context

Manual drains, the hosted loop and the Billing timer share one batch method. SQL increments each attempt on claim and guards each result by that attempt.

## Goals / Non-Goals

Overlap independent sends without changing claims, retry delays, timer limits or ordering for existing callers. No distributed concurrency cap or lease renewal.

## Decisions

Keep the sequential loop at one. Use Parallel.ForEachAsync with bounded workers otherwise. Pass the original caller token to each row so a sibling SQL failure cannot cancel a send already accepted by the broker. Count outcomes atomically. Compare grouping and deferred status writes separately because both widen the window for replay after a crash. Multiple claim owners remain independent.

## Risks / Trade-offs

Concurrency changes completion order and increases SQL pool pressure. Require thread-safe transports and independent connections. Measure the slowest batch against the lease and the whole drain against the tick interval. Roll back by setting one.
