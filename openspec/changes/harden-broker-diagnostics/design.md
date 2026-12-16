## Context

The SDK exposes non-nullable numeric counts. An omitted XML element can therefore look like zero. The public CLI currently forwards its settings delegate only for SQL.

## Goals / Non-Goals

Preserve accurate inspection through the existing SDK and CLI. Keep SQL, delivery, settlement, inventory pagination policy and browser features out of scope.

## Decisions

Use SDK page responses to verify count presence without issuing extra management calls. Exercise the real SDK parser with a local HTTP fixture. Keep the existing public CLI signature and add a reader factory overload for deterministic broker tests. Reuse table sanitization and JSON conventions. Inspect only known metadata and classify errors by status and reason.

## Risks / Trade-offs

Response formats may change. Treat missing evidence conservatively and test multiple entities and partial counts. Keep cancellation and receiver disposal with their existing owners.
