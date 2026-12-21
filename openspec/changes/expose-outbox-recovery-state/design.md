# Design

## Context

Schema 005 stores retries separately from scheduled delivery. The dispatcher clears errors on claim but retains the retry date.

## Goals / Non-Goals

Match dispatcher eligibility in read-only inspection. Leave dispatch, schema deployment and recovery actions unchanged.

## Decisions

Use one SQL UTC observation and one CASE expression for projection and filtering. Prefer terminal states, then claims, then retry dates, then legacy error or pending. Preserve numeric JSON status and add its name. Reuse the fixed error summary.

## Risks / Trade-offs

A configured lease in whole seconds must match all inspected dispatchers. Omit it for mixed leases. Results are snapshots and require a new query to refresh.
