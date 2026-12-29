## ADDED Requirements

### Requirement: Shared state for hosted Billing
The Billing sample SHALL reject process-local saga persistence at startup when a nonblank WEBSITE_SITE_NAME identifies a hosted site or BillingRequireSharedState is true.

#### Scenario: Unsafe hosting
- **WHEN** shared state is required and BillingSqlEnabled is missing, false or invalid or BillingSql is blank
- **THEN** registration fails before listeners start with guidance on both settings

#### Scenario: Invalid flag
- **WHEN** BillingRequireSharedState is present but empty or malformed
- **THEN** registration fails with the setting name

#### Scenario: Explicit shared store
- **WHEN** hosted Billing enables SQL with a supplied connection
- **THEN** registration selects SQL saga persistence and durable dispatch

#### Scenario: Local development
- **WHEN** neither marker is set and SQL is disabled
- **THEN** Billing retains its in-memory saga store

#### Scenario: Hosting review
- **WHEN** an operator prepares SQL Billing and direct Inventory for scale
- **THEN** the guide distinguishes shipped settings from trial settings and explains scale, lease and rollback checks
