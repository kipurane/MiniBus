## Context

The existing alias test supplies an empty body to the SQL outbox reader. A reader and writer that change together can hide a compatibility break.

## Goals / Non-Goals

Exercise historical inputs in quick checks for queued messages and isolated SQL Server checks for persisted records. Leave broker delivery, database schema upgrades and automatic upcasting outside this change.

## Decisions

Use hand-authored version-one examples with a removed field and a missing optional field. Pass a stored row through the SQL operation reader, Service Bus dispatcher, recording sender and Functions processor. Load and save a seeded saga through SQL persistence separately because saga lookup uses a CLR key. Check incompatible JSON through the same processor as the valid queued message.

## Risks / Trade-offs

Synthetic examples cover specific shapes only. Applications need fixtures from their own deployments and must verify saga lookup keys before upgrades.
