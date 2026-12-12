# Proposal

## Why

Repeatedly claiming the oldest failed SQL outbox rows can indefinitely delay healthy operations. A host-wide pause still leaves the same failures at the front of the next batch.

## What Changes

- **BREAKING** Apply a new SQL migration before starting upgraded dispatchers. Failure now defers a row and eventually quarantines it for operator review.
- Configure a positive delay and attempt limit per dispatcher. Persist the retry time or quarantine timestamp for both decode and transport failures.
- Let subsequent claims reach later work even if the failed batch is already due again. Preserve bounded drains, identity, lease recovery and failure reporting.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `sql-inbox-outbox` will bound automatic retries and make quarantine inspectable in SQL.

## Impact

SQL Server and Azure SQL deployments need the additional packaged script. Changes affect the SQL store, persistence options, tests and operator guidance. Transport and handler APIs stay unchanged.
