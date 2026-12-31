# Design

## Context

Dispatch state cannot prove non-delivery. Local SQL readers can inspect one database. Shared deployments authorize only one endpoint.

## Goals / Non-Goals

Reconcile a bounded set of trusted local observations. No requeue, recovery ticket, broker scan or shared cross-endpoint access.

## Decisions

Look up one current quarantine row by GUID. Use a server-owned file per operation scoped to this deployment, sender and stored outgoing ID. It supplies explicit receiver allowlisting and optional dated confirmations from broker traces and business ledgers. A catalog alone cannot establish historical subscribers. Query each listed inbox independently with exact keys and return only timestamps and source labels. Render on local selection and cancel stale requests.

## Risks / Trade-offs

The host operator must maintain the allowlist and evidence. Missing data, retention and partial scope always leave uncertainty. Limit fan-out to 32. Treat the preview as a point-in-time investigation, never permission to replay.
