# Design

## Context

Doctor checks every declared endpoint against one five-minute freshness limit. Metrics omit IDs.

## Goals / Non-Goals

Provide a local two-process example. Scale-out aggregation and durable telemetry are out of scope.

## Decisions

Link shared sample code into each worker. A dedicated logging provider counts terminal outcomes under a lock. A hosted service publishes every 30 seconds independent of traffic. Inventory owns inventory.json. Billing reads that file and owns processing.json with the earlier timestamp so one worker cannot refresh another. Use a same-directory rename to keep readers away from partial writes.

## Risks / Trade-offs

Use a fresh private directory and one process per endpoint. Restart resets counters. Restrict examples to sample GUIDs, SQL outbox IDs and delayed retry IDs. Missing evidence can prevent doctor from passing. Retry I/O failures on the next tick without interrupting processing.
