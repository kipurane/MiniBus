# Design

## Context

The browser compares a single destination with SQL history. The CLI already groups one sample in Tooling Core.

## Goals / Non-Goals

Reuse grouping and access checks. Keep individual rows unchanged and recovery out of scope.

## Decisions

Opt in with groups=true on the audited Peek route. Cap before grouping and project representative sequence numbers as text. Use the existing bounded management reader for the matching destination with a separate observation timestamp. Configure trace viewer links on the server.

## Risks / Trade-offs

Inventory can lag, omit counts or fail. Bound the wait and label absent evidence unknown. Treat the two sources as independent and require the same namespace for configured credentials.
