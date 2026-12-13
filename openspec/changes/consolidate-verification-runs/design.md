# Design

## Context

The wrapper runs quick in process and delegates other commands to child runners that own teardown and atomic JSON publication.

## Goals / Non-Goals

Preserve the supplied JSON entry point, stage ownership and live Azure exclusions. Keep raw process output and TRX data out of reports.

## Decisions

Allocate a private directory per invocation, publish an initial snapshot and assemble only that directory's stage files. Use versioned summaries for multi-stage runs and retain single-stage schema. Keep preflight predictions distinct from command exit status. Use temporary TRX results for offline counts. Add a dedicated main ruleset after verifying the PR check and existing protection.

## Risks / Trade-offs

Concurrent readers should select the unique directory because the shared entry point can change. A hard kill can leave an incomplete snapshot. Reporting failures must preserve earlier errors.
