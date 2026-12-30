## Context

Inventory uses direct processing with immediate retries and manual settlement. A message inbox would miss repeats with new IDs.

## Goals / Non-Goals

Persist the reservation itself. No outbox, broker changes or stock accounting.

## Decisions

Use a sample-owned table and serialized key lookup with update locks. Compare details in .NET using ordinal string and integer comparisons. The key pairs binary invoice bytes with their length because SQL Server pads binary comparisons with zero bytes. This preserves case, trailing spaces and trailing NULs. Return success for matching repeats without logging another reservation. Propagate failures to existing recoverability.

## Risks / Trade-offs

Concurrent writes may wait. Retain rows across the entire replay horizon. Configure a shared database and schema before enabling all workers. The SQL test fixture owns a disposable schema and uses recording settlement actions.
