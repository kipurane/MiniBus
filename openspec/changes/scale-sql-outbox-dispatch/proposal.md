# Proposal

## Why

One slow broker round trip currently holds up every later row in a SQL outbox batch. Independent rows can overlap within a fixed resource budget.

## What Changes

- Allow opt-in bounded concurrency inside each claim. Retain sequential defaults and independent status writes.
- Compare alternatives and verify timer capacity against a local workload.

## Capabilities

### Modified Capabilities

- `sql-inbox-outbox` gains a per-batch concurrency limit.

## Impact

SQL persistence options, manual and hosted dispatch, timer consumers, tests and scaling guidance. No schema or transport changes.
