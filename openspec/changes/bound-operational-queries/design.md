# Design

## Context
SQL already caps lists at 500. Timestamp ties and unbounded SDK enumeration complicate investigation.

## Goals / Non-Goals
Measure representative history before paging. Preserve read-only contracts. No schema migration or broker recovery.

## Decisions
Use one extra row and seek by descending timestamp and primary key. Treat cursors as untrusted positions and always reapply filters. Keep array bodies with continuation headers. Bound SDK pages and rows independently and cap health fan-out. Store searches as browser fragments and local bookmarks. Reuse shared export authorization and auditing.

## Risks / Trade-offs
Mutable rows can move across pages. Searches may contain business identifiers. Broker inventory is a bounded sample with no snapshot guarantee.

## SQL baseline before pagination

On local SQL Server, a disposable database used schema scripts 001 through 005 in order. Seed 50,000 inbox rows one second apart, cycling through five endpoints and 1,000 correlations with empty JSON headers. Add one pending outbox operation for each of the 10,000 rows belonging to the second endpoint. Capture actual plans using `SET STATISTICS XML ON` and reads using `SET STATISTICS IO ON`. Drop the database after measuring.

| Query shape | Physical operators | Logical reads |
| --- | --- | --- |
| Latest 100 inbox rows ordered by processing time descending | Clustered scan, sort, parallelism, top | 1,404 inbox |
| Same limit and order for one correlation with the legacy JSON fallback | Clustered scan, compute scalar, filter, sort | 354 inbox |
| Preview up to 1,000 inbox deletions older than an hour, excluding pending or future outbox work | Clustered scan, index scan and clustered seek, nested loops, merge join, top, aggregate | 12 inbox and 6 outbox |

This single synthetic sample shows that limiting results can still scan history. The inexpensive preview depends on finding eligible rows early. Recheck plans on deployment data before adding indexes, especially for sparse cleanup candidates and legacy headers. No schema change is required.
