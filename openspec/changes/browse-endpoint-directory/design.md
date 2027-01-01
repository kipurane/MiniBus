## Context

The processing export lacks environment and attempt totals. A zero failure count cannot prove inactivity.

## Goals / Non-Goals

Keep both local layouts usable offline. Exclude shared access, exporter changes and historical trends.

## Decisions

Fetch a trusted ActivityFile through a separate GET after declarations arrive. Validate one completed UTC interval and unique exact pairs. Per-row truncation prevents interpreting sampled zero as inactivity. Show failure evidence even for partial samples. Filter the original declarations locally before grouping and retain options across refinements.

## Risks / Trade-offs

Operators supply the snapshot and must account for all replicas. Label results by interval since old files may remain on disk. Reject invalid snapshots as a unit to avoid ambiguous matches.
