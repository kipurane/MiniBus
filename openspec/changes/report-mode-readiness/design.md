# Design

## Context

Integration uses a selected container API socket and Compose. Aspire verification uses the runtime CLI directly and requires Functions Core Tools. Both allocate ephemeral ports.

## Goals / Non-Goals

Show every mode in one report, including both workflows used by full. Keep existing launch and cleanup paths unchanged.

## Decisions

Reuse the port allocator for short, independent reservations and share Aspire's port list with verification. Probe the runtime in each launch context. Keep default launch and suite entries for existing readers. Add separate isolated outcomes with fixed diagnostic text. A single report lets contributors compare modes without repeating runtime checks.

## Risks / Trade-offs

Ports may become busy after probing. Readiness predicts prerequisites only. The aggregate JSON outcome can include blockers for unused modes.
