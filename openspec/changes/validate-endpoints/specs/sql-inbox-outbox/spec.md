## ADDED Requirements

### Requirement: SQL startup schema compatibility
SQL persistence SHALL offer a cancellable read-only check of the configured tables and required columns for enabled processing features.

#### Scenario: Missing upgrade
- **WHEN** durable dispatch validation encounters an outbox without the retry columns
- **THEN** validation fails with migration guidance and leaves the schema unchanged

#### Scenario: Compatible schema
- **WHEN** the configured tables support the active inbox, outbox and saga features
- **THEN** validation succeeds without requiring tables for disabled features
