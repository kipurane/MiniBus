# Design

## Context

Both SQL commit paths accept a message without a prior reservation. Direct session consumers rely on this. SQL also enforces a unique index on the deterministic outgoing ID derived from the inbound identity and operation.

## Goals / Non-Goals

Keep the switches on the processor and preserve explicit session and dispatcher contracts. No schema migration, ambient transaction enlistment or new settlement mechanism is needed.

## Decisions

- Validate the pair after configuration and capture the validated mode at processor construction. This protects retries from mutable options and covers direct construction outside dependency injection. Reject outbox-only because a repeated delivery could collide after business work has run.
- With both off, bypass session resolution entirely. With an active session always reserve before handling. Choosing whether to collect operations then controls direct dispatch. Changing SQL commit to infer mode from a missing reservation would break existing session callers.
- Exercise caller transactions through a test factory returning a fresh session over the caller's connection and transaction. Use processing without settlement so the caller can commit first.

## Risks / Trade-offs

- Direct dispatch survives rollback and can repeat. Use idempotent downstream handlers or keep the outbox enabled.
- Bypassing sessions leaves separately configured saga persistence standalone. Keep the inbox enabled for shared saga transactions.

## Migration Plan

Keep both switches on for durable processing across upgrades and rollback. Replace any outbox-only configuration before upgrading. Older versions can still write an inbox row with both switches off.
