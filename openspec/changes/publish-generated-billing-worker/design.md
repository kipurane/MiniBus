# Design

## Context

Billing already owns the contracts, routes, SQL configuration and deployment identity.

## Goals / Non-Goals

Exercise actual bindings and a single scheduled owner. Keep hosted scale and downstream consumers outside this check.

## Decisions

Replace the two thin wrappers with equivalent assembly declarations. A second worker project would duplicate deployment configuration. Discover generated types by assembly during endpoint validation and use the same assembly for acceptance cases. Preserve function names and the processor's settlement and retry ownership.

## Risks / Trade-offs

Worker SDK discovery must see generated methods. Inspect published metadata and launch both outputs on private ports with one disposable SQL, emulator and storage stack. Inject a transient SQL failure only in that stack. Check committed work before enabling the timer and reconcile the subscription and outgoing work after drain.
