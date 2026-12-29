## Purpose

Provision repeatable MiniBus infrastructure and bound the lifetime of disposable environments.

## ADDED Requirements

### Requirement: Reference deployment
The deployment SHALL provide modular Functions, messaging, SQL, storage and monitoring with scoped access and no embedded credentials.

#### Scenario: Deploy Billing
- **WHEN** an operator selects Billing
- **THEN** the worker and dispatcher share SQL and reach the configured queues and filtered subscription with managed identities
- **AND** instructions cover ordered schema installation, publication and doctor checks

#### Scenario: Existing configuration
- **WHEN** Billing has a ServiceBus connection string
- **THEN** it continues to take precedence over identity configuration

### Requirement: Disposable environment
The reference SHALL support a dedicated benchmark with explicit positive spending and duration limits and protect shared resources.

#### Scenario: Select benchmark
- **WHEN** benchmark infrastructure is requested
- **THEN** limits are required and the dedicated receiver targets MiniBusBenchmark and minibus-benchmark without Billing traffic

#### Scenario: Remove environment
- **WHEN** the operator cannot confirm exclusive ownership of all children and data, or the managed inventory differs from the reviewed snapshot
- **THEN** cleanup refuses deletion and preserves shared resources
