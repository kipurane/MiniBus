## Context

Local Health already serializes manual and live reads. SQL groups retained rows by binary endpoint and length.

## Goals / Non-Goals

Expose evidence of waiting and draining. Exclude worker liveness assertions, recovery actions and persistent sampling.

## Decisions

Pass the last successful SQL timestamp to the next HTTP read. Count retained dispatch timestamps in (previous, current] over one to 300 seconds. This avoids treating quarantine or deletion as dispatch. Keep the existing SQL API and add an interval overload. Follow SQL sampler eligibility and the tooling lease option. Use endpoint and outgoing ID examples.

## Risks / Trade-offs

Cleanup and clock skew can hide sends. Label retained evidence and document aligned clocks. Reset after missing SQL. Avoid inferring expiry from a default lease.
