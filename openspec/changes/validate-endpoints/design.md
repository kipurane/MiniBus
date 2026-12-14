# Design

## Context

The Functions trigger receives untyped broker messages. A route or an identity may belong to another endpoint. Processing permits zero handlers and defaults to direct delivery without a persistence factory.

## Goals / Non-Goals

Validate explicitly declared local inputs before hosted services start. Keep broker provisioning, remote dispatcher liveness, outgoing route coverage across shared schemas and schema deployment outside this check.

## Decisions

- Use the generic host starting phase and resolve final registrations in a disposable scope. Check actual handler construction without invoking business code. Preserve runtime behavior for hosts that omit validation.
- Declare queue and subscription contracts alongside trigger constants. Compare mapped destinations and use the scheduler's route lookup for retries. Receive-only endpoints can omit outbound routes. Require a declared local retry queue for each retried contract.
- Verify expected wire identities when supplied and round-trip the effective identity otherwise. Check saga mappings against implemented handler contracts.
- Identify hosted dispatch via a Core marker on the hosted service. Require an explicit external or manual owner otherwise. Use a provider capability on the active session factory for read-only schema validation because the scripts have no version table.

## Risks / Trade-offs

Input declarations can drift from attributes. Share constants and use IncludeTriggersFrom to check literal queue, topic and subscription names against function parameters. Settings expansion remains application-owned. Startup constructs handlers and needs SQL connectivity for SQL processing. Keep constructor effects small and deploy scripts before rollout. Removing validation restores the previous startup path.
