# Design

## Context

The SQL store increments AttemptCount on claim. Both decode failures and transport failures reach MarkFailedAsync. A bounded drain may end on the first failed batch and a hosted worker may sleep until retries are due.

## Goals / Non-Goals

Give later rows a turn across processes and restarts. Keep current drain bounds, exceptions, cleanup policy and at-least-once delivery. Claim ownership tokens, operator replay APIs and new tooling views remain separate work.

## Decisions

- Store nullable NextAttemptUtc and QuarantinedUtc on the operation. SQL Server records one of these timestamps in the same update as claim release and LastError. A separate quarantine table would split history and identity.
- Use SQL time and order due rows by retry time or original creation time, then ID. Sorting by creation alone can repeat the failure after a long poll. Always prioritizing new work could instead starve retries. DueTime still represents broker scheduling.
- Default to ten attempts and a 30-second initial delay, doubling through six increases (32 minutes at the defaults). Bound the configured seconds so the largest delay fits SQL DATEADD. This spreads attempts during outages without an unlimited retry loop.
- Use the existing claim count, including abandoned claims. Enforce the limit on recorded failure only. Filtering solely by count could strand an interrupted last attempt. A legacy row already over the limit gets a chance to succeed.

## Risks / Trade-offs

- Ordering by readiness can require a sort. Measure production query plans before adding indexes.
- A long outage can quarantine valid operations. Monitor quarantine and investigate before deliberate recovery. Existing opt-in failed retention can discard undispatched work.
- Lease expiry still allows overlapping sends and stale status updates. Size leases for full batches and keep receivers idempotent.

## Migration Plan

Stop old dispatchers, apply all packaged scripts in order through 005, and deploy consistent settings across workers. Existing rows need no backfill. Keep dispatch paused during rollback until deferred and quarantined work is reconciled because older workers ignore the new columns.
