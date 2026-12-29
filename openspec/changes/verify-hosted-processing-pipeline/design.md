# Design

## Context

The sample has handwritten triggers. The acceptance suite already owns emulator probes and serial access.

## Goals / Non-Goals

Exercise generated entry points with real locks and SQL. Leave Functions scheduling and scale measurements to Azure.

## Decisions

Generate wrappers in the test assembly. Forward worker completion to the receiver, count only successful settlements and isolate each SQL schema. Reuse the baseline offer count and sender faults. Fail after staging handler work to exercise processor rollback. Hold the timer until backlog counts are verified, then invoke its real entry point.

## Risks / Trade-offs

Use an exclusive broker and bounded execution. Staged consumption avoids holding locks during the outage but changes latency. Scheduled timeouts remain on the disposable broker.
