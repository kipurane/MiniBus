# Design

## Context

PersistenceBehavior already reserves the inbox in the attempt scope before handlers and sagas. The SQL session owns the connection or borrows it from the caller.

## Goals / Non-Goals

Reuse that transaction for sequential ADO.NET commands. Independent connections, direct sends, distributed transactions and producer sessions are outside this change.

## Decisions

An optional Core session interface binds provider services for the downstream pipeline. Dispose the binding before commit on all exits. Existing sessions need no changes. The SQL provider resolves its scoped command factory when registered, avoiding ambient state and a SQL dependency in the adapter. Both transaction owners use the same path.

## Risks / Trade-offs

Commands expose their underlying connection. Document borrowed ownership and require handlers to finish work before returning. Longer commands extend lock duration. Test a database rejection during outbox capture to cover work already performed by handlers and sagas.
