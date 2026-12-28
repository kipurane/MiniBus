## Context

The benchmark already owns an isolated database, queue and disposable stack.

## Goals / Non-Goals

Prove overlapping processes and durable recovery locally. Exclude host scaling, throughput, and live Azure.

## Decisions

Use a separate mode of the benchmark executable. Coordinate child processes through pipes so the parent can kill them at known boundaries. Observe SQL blocking for a duplicate and hold two saga snapshots across a write. Age the claimed row in the disposable database for deterministic lease expiry. Use real peek locks and completion.

## Risks / Trade-offs

Redelivery can take a full lock duration. Bound waits and terminate owned children on exit. The isolated runner owns container teardown. Explicitly separate correctness results from capacity measurements.
