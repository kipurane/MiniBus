# Design

## Context

The Listen credential supports bounded DLQ peeks. Inventory requires separate privileges and cannot provide an atomic total alongside a peek.

## Goals / Non-Goals

Support local incident triage through the CLI and shared model. Leave browser presentation, persisted history and recovery outside this change.

## Decisions

Use one target per invocation, preserving topic context. Map known reasons at the provider boundary and extract only W3C trace IDs. Keep extra metadata out of peek serialization. Group in Core and link locally in the CLI. Use UTC enqueue buckets because the peek supplies no reliable failure timestamp.

## Risks / Trade-offs

A peek can miss newer messages. Label all results as samples, retain unknowns and explain that enqueue patterns cannot establish failure rates.
