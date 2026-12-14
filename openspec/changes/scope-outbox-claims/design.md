# Design

## Context

The SQL session persists the inbox endpoint on every outgoing operation. Manual, timer and hosted dispatch use the same store.

## Goals / Non-Goals

Support per-producer workers alongside the existing central deployment model. Routing, schema, retention and transport semantics stay unchanged.

## Decisions

Snapshot the optional name at store construction. Add a parameterized equality predicate inside the atomic claim query only for scoped workers. This preserves the default query and follows inbox collation. Filtering after selection would consume attempts and could starve the intended worker. Lease expiry, retry eligibility and attempt tokens remain in force.

## Risks / Trade-offs

An unscoped worker still sees all rows. Stop incompatible workers before switching and cover every producer, including historical names. A typo can leave work pending. Operators should monitor backlog by endpoint and use names distinct under database collation.
