# Spec Delta

## ADDED Requirements

### Requirement: Invalid metadata permits a minimal audit
MiniBus SHALL audit malformed metadata without capturing bodies, custom headers or unvalidated claim-check details, even when body capture is enabled. Missing identifiers on rejected input SHALL have a fallback.

#### Scenario: An invalid reference cannot be parsed
- **WHEN** invalid metadata leads to a dead-letter decision
- **THEN** the audit contains the outcome, available identifiers and failure type without parsing the invalid reference again

#### Scenario: The writer fails
- **WHEN** writing the minimal record fails
- **THEN** the audit failure propagates without settlement or retry

### Requirement: Audit capture can be restricted
MiniBus SHALL exclude sensitive application headers and support disabling body capture and redacting exception text in both header and recovery fields.

#### Scenario: Redacted successful delivery
- **WHEN** a queued retry with previous exception text succeeds with body capture disabled and exception redaction enabled
- **THEN** the audit retains recovery counts and excludes the payload, sensitive headers and previous exception text
