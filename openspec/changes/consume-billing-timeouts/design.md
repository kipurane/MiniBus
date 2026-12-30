# Design

## Context

Billing already maps the scheduled destination and correlates by invoice ID. SQL retains completion and deduplicates message IDs.

## Goals / Non-Goals

Close the receive path without changing framework behavior, production timing or payment policy.

## Decisions

Use the existing wrapper generator and processor so settlement follows persistence. Scope the existing trigger role to the additional queue. Test the real dispatcher by advancing one pending due time in a unique test schema after checking the original delay. This avoids a runtime override.

## Risks / Trade-offs

Inspect queued messages before rollout and apply permissions first. Roll back the worker to pause consumption while preserving SQL history. Local tests cannot establish hosted RBAC propagation.
