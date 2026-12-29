# Design

## Context
Use the SQL-backed emulator fixture so prerequisite checks, CI discovery and isolated stack cleanup stay shared.

## Goals / Non-Goals
Exercise application version skew with real broker settlement and transactional SQL effects. Exclude runtime version skew and hosted scale.

## Decisions
Use separate providers with distinct CLR commands under one stable name and a shared saga data type. Add a nullable application column after two initial invoices. Deliver their continuations concurrently to different revisions so neither depends on lock timing. Roll back code while retaining the expanded schema. Compare business rows, saga totals and identities, inbox and outbox after each phase.

## Risks / Trade-offs
Use unique invoice IDs and check ownership before settlement on the existing batch test queue. Run with isolated infrastructure to avoid other consumers. Retain the current framework schema throughout.
