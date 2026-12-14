# Design

## Context

The SQL store uses server UTC and configurable lease seconds. Release selects a stable .NET 10 SDK in a temporary checkout. Direct handler tests depend only on Core.

## Goals / Non-Goals

Provide on-demand diagnostics, read-only readiness and sequential processor tests. Avoid background queries, global clock replacement and broker emulation.

## Decisions

Use a parameterized aggregate with the same lease rounding as dispatch. Inspect installed stable SDKs separately from root SDK selection. Keep raw tool output private. Use a separate test package with a real processor, in-memory saga persistence and an optional sequential inbox for duplicate tests. Keep production clock defaults unchanged.

## Risks / Trade-offs

Health queries scan matching rows and should run at an operator-selected cadence. A simulated inbox cannot prove SQL transaction semantics. Real SQL and emulator tests remain separate.
