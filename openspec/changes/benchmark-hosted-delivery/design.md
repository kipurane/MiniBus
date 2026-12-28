## Context

The local benchmark owns both receiver and dispatcher. Hosted receivers can restart independently.

## Goals / Non-Goals

Exercise the Functions Service Bus trigger and MiniBus transport and SQL APIs. Keep dispatch on the driver for comparability. Do not provision resources, modify runtime defaults or infer safe production limits.

## Decisions

Use a dedicated database and queue. A random run ID partitions saga keys and receipts. Write a receipt only after explicit broker completion. Time receipt observation on the driver to avoid clock skew. Reconcile per-index effects, retry duplicates and persisted counters. Run cold candidates separately so operators can confirm startup with host traces.

## Risks / Trade-offs

Polling and receipt writes inflate latency. A crash between completion and evidence fails the run. A shared database would allow dispatching unrelated work, so require a reserved database name and exclusive disposable deployment. Cost attribution and CPU profiles need operator evidence.
