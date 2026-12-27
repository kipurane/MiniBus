## Why

SQL can discard distinct deliveries or load the wrong saga when its collation folds differences that scoped dispatch preserves.

## What Changes

- **BREAKING** Require migration 006 for exact SQL keys, update schema checks and document rollout.
- Match UTF-16 values including trailing spaces in persistence and scoped dispatch.

## Capabilities

### New Capabilities

### Modified Capabilities

- `sql-inbox-outbox` — exact inbox reservation and lookup.
- `sql-saga-persistence` — exact correlation and type matching.
- `tooling-local-operations` — preserve inbox pagination when SQL text would tie.

## Impact

SQL schema, persistence, deployment inspection, tests and upgrade instructions. Applications still own migration.
