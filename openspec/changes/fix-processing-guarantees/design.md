# Design

## Context

Functions reserves the inbox before validation, invokes handlers then sagas, commits, audits and settles. Core permits an empty handler set.

## Goals / Non-Goals

Preserve pipeline ordering and direct dispatch. Leave schema and standalone Core invocation unchanged.

## Decisions

Use actual handler invocation and enabled saga mappings to distinguish missing consumers without resolving handlers twice. Fail permanently before commit. Normalize missing or blank correlation at header loading using broker correlation then logical ID, including retry copies and duplicates. Let SQL capture serialized payloads through a persistence extension so the configured serializer owns the snapshot. Keep dispatch IDs and transaction ownership in SQL.

## Risks / Trade-offs

Command endpoints relying on silent discard must register a consumer. Serialization can now fail in the handler phase. Exercise duplicate skips, audit failure, saga-only commands, ignored events and claim-check replay.
