# Design

## Context

Applications own dispatch schedules and cleanup. SQL has no registry of intended routes or hosts.

## Goals / Non-Goals

Check a SQL outbox deployment without running a dispatcher, receiving messages, querying Azure Monitor or creating storage. Runtime write access and host liveness remain outside this check.

## Decisions

Use a non-secret JSON deployment export for endpoint ownership, expected queues and subscription SQL rules, retention windows and retry settings. Compare it with SQL catalogs and undispatched endpoint names, management GETs, Blob container properties and the existing processing export. Reuse shared result records across output formats. Require metadata visibility before diagnosing missing objects. Use fixed diagnostics and ordinal positions for manifest entries to avoid echoing filters or exception text.

## Risks / Trade-offs

Exports can drift from running hosts. Document provenance and check telemetry freshness. Restrict filter comparisons to exact SQL expressions including unexpected rules, since evaluating arbitrary expressions could hide drift. Denials and absent inputs leave the report incomplete.
