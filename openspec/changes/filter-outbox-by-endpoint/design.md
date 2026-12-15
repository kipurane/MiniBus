# Design

## Context

The SQL session writes the inbox endpoint into Outbox.EndpointName. Manual, hosted and timer dispatch use the same store and atomic UPDATE.

## Goals / Non-Goals

Isolate claims before decoding. Leave writes, retention, custom stores and transport route validation unchanged.

## Decisions

Snapshot the optional DispatcherEndpointName at store construction. Add a parameterized predicate inside the bounded selection only when configured. Use binary comparison and byte length for exact Unicode names even on case-insensitive databases with padded comparisons. Filtering after selection would consume foreign attempts. Keep the existing retry, lease and status token checks.

## Risks / Trade-offs

An unscoped worker still competes for every row. Stop incompatible workers before rollout and cover each producer including historical names. A selective dispatcher may scan more rows. No schema migration is required.
