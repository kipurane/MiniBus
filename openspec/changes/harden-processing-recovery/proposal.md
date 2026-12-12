# Proposal

## Why

Invalid metadata can cause repeated attempts, fail delayed scheduling or prevent auditing and dead-lettering. During an outage, per-message immediate retries multiply dependency calls across deliveries and can spread sensitive data through diagnostics.

## What Changes

- **BREAKING** Reject malformed retry counters and invalid claim-check metadata before business work. Treat these and missing or unknown contracts as permanent, with a distinct dead-letter reason or propagation. Preserve transient payload retries.
- Allow applications to classify additional permanent exceptions and share an optional budget for immediate retries.
- **BREAKING** Exclude common credential headers from child operations and stored header snapshots by default. Allow additional names, exception text redaction and audit body suppression.

## Capabilities

### New Capabilities

### Modified Capabilities

- `basic-recoverability` covers permanent failure, retry pressure and exception text.
- `azure-functions-adapter` covers validation and header propagation.
- `audit-blob-writer` covers metadata-only audit and redaction.
- `sql-inbox-outbox` covers stored diagnostic data.

## Impact

Core, Azure Functions and SQL persistence options gain configuration. No new dependencies, database changes or broker resources are required. The budget is local to the configured instance.
