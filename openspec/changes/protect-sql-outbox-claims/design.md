# Design

## Context

SQL assigns a fresh row ID at capture. Each atomic claim increments AttemptCount and returns it alongside the stored data. The outgoing message ID stays constant for replay. The existing status methods take only the row ID.

## Goals / Non-Goals

Protect the dispatch state for every scheduler and for failures before deserialization completes. Keep bounded drains and retry policy intact. Broker deduplication, parallel dispatch and automatic renewal are outside this change.

## Decisions

- Use the existing attempt number as a per-row fencing token. A new GUID column would duplicate the generation already stored and require a migration. Carry the number separately for undecodable rows.
- Guard each update in SQL by ID, attempt number, outstanding claim and unfinished state. A separate read would race a reclaim. Expiry permits takeover. Until takeover the current attempt may finish, avoiding unnecessary replay.
- Replace ID-only methods with Try methods returning whether SQL matched. A silent compatibility path would bypass ownership. A rejected write is an expected race. Count it as a failed operation, distinguish it in operation metrics and avoid a second write after rejected success.
- Measure sequential full batches with simulated send latency against the default lease. Renewal adds periodic SQL work and cannot eliminate duplicates during stalls.

## Risks / Trade-offs

- Resetting the counter can reuse a token → preserve the attempt history for each row and stop workers before manual recovery.
- Two sends can overlap → size the lease for a full batch, preserve outgoing IDs and require idempotent consumers.

## Migration Plan

Stop old dispatchers, update direct callers and custom stores together, then restart. No script beyond 005 is required. Roll back only with dispatch paused and old attempts stopped. Older code has no ownership check.
