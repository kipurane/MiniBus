# Spec Delta

## ADDED Requirements

### Requirement: Persistence supports redacted diagnostics
MiniBus SHALL exclude sensitive application headers from processor-created inbox snapshots and allow redacting received exception text and outbox failure details.

#### Scenario: Inbox commits after a retry
- **WHEN** a redacting endpoint commits a retried delivery
- **THEN** the stored inbox headers retain ordinary application metadata without credential headers or exception text

#### Scenario: Dispatch fails with redaction enabled
- **WHEN** the SQL store records a failure with outbox error redaction enabled
- **THEN** LastError contains only the exception type and ownership, attempt and backoff rules still apply
