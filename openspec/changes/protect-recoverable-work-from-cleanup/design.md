# Design

## Context

Failed sends clear the claim and set LastError. The old deletion predicate therefore matches retry and quarantine rows. SQL cleanup runs explicitly across the configured tables.

## Goals / Non-Goals

Preserve recovery and show one batch of impact. Leave saga completion, Blob lifecycle, manual recovery and job scheduling with their current owners.

## Decisions

Share eligibility SQL between read-only preview and independent DELETE statements. Capture one UTC clock per call. Keep inbox entries for pending or future scheduled work on the same endpoint and message. Require both dispatch and any scheduled due time to precede the outbox cutoff. Use the old failure predicate only to count exposure by state across the table. Give custom stores a default unsupported preview.

## Risks / Trade-offs

Preview can drift during dispatch. Each delete rechecks eligibility and earlier batches may commit before a later failure. Risk counts can scan history. Storage can grow during outages and older binaries can still delete failures.
