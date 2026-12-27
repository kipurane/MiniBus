## Context

Text equality depends on database collation and pads trailing spaces even with BIN2.

## Goals / Non-Goals

Match exact identity in persistence. Keep the existing search filters and pipeline ordering. Order inbox timestamp ties by exact keys and restart outstanding pages on upgrade.

## Decisions

Index computed binary projections of the existing Unicode columns. Use the same keys for reads and writes. Keep the existing scoped dispatcher comparison and align inbox cleanup. Probe the keys at startup and check index shape in doctor.

## Risks / Trade-offs

Index rebuilds require downtime and indexed computed columns require standard SQL SET options. Preserve existing rows and the existing saga index size limit.

## Migration Plan

Stop writers, back up, apply scripts in order and verify readiness. Restore the backup for rollback before accepting new traffic. Previously suppressed work requires operator reconciliation.
