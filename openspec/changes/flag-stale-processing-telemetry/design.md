## Context

Health reads a local processing export independently of SQL and broker inventory. Doctor already uses a five-minute limit.

## Goals / Non-Goals

Identify stalled exports during incident triage. Keep historical drill-downs. Exclude automatic polling and changes to exit codes or storage.

## Decisions

Derive freshness from observedUtc on the server for each snapshot. Use the same comparison in doctor. Ignore any flag in the input. Preserve null for unavailable sources so clients can distinguish an interrupted read from an old observation.

## Risks / Trade-offs

A snapshot ages while open. Label the warning at snapshot time and document manual refresh. Slow exporters may trigger the warning even when workers are healthy.
