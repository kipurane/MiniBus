# Design

## Context

Cleanup commits two bounded statements independently. Outgoing IDs repeat on replay, and eligibility for dispatch cleanup does not imply actual deletion.

## Goals / Non-Goals

Preserve duplicate suppression until all matching rows disappear and keep SQL lookups exact. Keep dispatch, existing keys, cleanup ownership and timeline association rules unchanged.

## Decisions

Retain inbox-first order. Check actual row existence by exact endpoint and incoming ID in preview and execution. This avoids predicting which batch will commit or requiring a transaction. Use binary comparisons plus byte lengths before SQL paging, including legacy JSON correlation lookup.

## Risks / Trade-offs

Linked reservations need another pass and can remain indefinitely with disabled cleanup. Existing missing reservations cannot be recovered automatically. Binary checks add residual predicates.
