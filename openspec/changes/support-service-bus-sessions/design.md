# Design

## Context

The Functions context copies allowed headers into outgoing operations. SQL retains those headers. Retry copies the original body independently.

## Goals / Non-Goals

Preserve one explicit business key per flow. Keep identity, persistence and settlement independent. Global ordering and session state storage are outside scope.

## Decisions

Use MiniBus.SessionId in the existing header API. On receive and retry trust only the broker property. Do not infer a key from correlation. Keep ordinary sensitive-header filtering. Opt in separately on each trigger and queue or subscription.

## Risks / Trade-offs

A lost lock can permit concurrent effects. Exercise settlement failure separately from exclusive broker ownership. Use opaque keys because headers can appear in diagnostics. Parallel outbox dispatch can reorder sends.

## Migration Plan

Deploy new session entities and listeners before switching producers. Drain old entities and reverse routing for rollback.
