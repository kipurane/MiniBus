# Design

## Context

The local Health view reads SQL, broker inventory and processing file observations through one protected endpoint. Shared sessions cannot open Health. The server marks exports older than five minutes.

## Goals / Non-Goals

Support hands-free observation within one mounted view. Leave authorization, sample exporters, source freshness and drill-down queries unchanged.

## Decisions

Default to manual snapshots. Offer 10, 30 and 60 second delays with 30 selected. Start and resume immediately when idle. Schedule one timeout after completion so slow reads cannot accumulate. Disable manual refresh during reads. Keep the last snapshot visible during automatic reads and clear it on failure. Abort automatic reads on pause or drill-down and ignore late completions. Resume monitoring when returning from details.

## Risks / Trade-offs

A slow provider extends the effective interval. Each tab polls independently and cancellation cannot undo server work. Manual mode limits idle load.
