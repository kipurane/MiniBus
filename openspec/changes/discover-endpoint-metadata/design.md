## Context

Startup validation resolves handlers and can contact SQL. Discovery must work offline.

## Goals / Non-Goals

Capture declared topology and ownership. Directory UI, observations, shared access and live validation are separate work.

## Decisions

Inspect unkeyed service descriptors and instance registrations before building a host. Use primary identities and typed fields only. Producers may supply declarations directly. Store one JSON document with one entry per replica. Normalize collection order and retain distinct variants for each ordinal environment and endpoint pair. Read only the configured local file through the existing access filter.

## Risks / Trade-offs

Factory registrations can hide types. Reject opaque metadata sources or mark factory handlers explicitly. Use public identifiers only, reject unsafe text and unknown fields and keep errors generic. Route tables describe available mappings, not evidence that a handler sends.
