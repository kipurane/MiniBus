## Purpose

Provide offline endpoint declarations for local inspection independently of operational data.

## ADDED Requirements

### Requirement: Offline declaration exchange
MiniBus SHALL export and load versioned catalog data without accessing providers or exposing configuration secrets.

#### Scenario: Worker export
- **WHEN** a configured worker supplies endpoint declarations
- **THEN** the catalog preserves environment, endpoint, primary message identities, handlers, inputs, outgoing mappings, persistence mode and dispatcher ownership without starting services

#### Scenario: Unrepresentable registrations
- **WHEN** a worker lacks a stable message mapping or uses open generic handler registrations
- **THEN** discovery rejects the declaration instead of silently omitting handlers or returning assembly-qualified names

#### Scenario: Invalid catalog
- **WHEN** an unsupported version, malformed data or unsafe metadata including credential schemes is supplied
- **THEN** the operation fails without echoing sensitive values

### Requirement: Local discovery
Tooling SHALL group replicas by exact environment and endpoint and flag conflicting declarations.

#### Scenario: Replica comparisons
- **WHEN** entries differ by collection order, declared content or environment
- **THEN** order alone does not conflict, different content including hosted versus named external ownership within one group retains conflicting variants and different environments remain separate

#### Scenario: Web read
- **WHEN** the local API reads the configured catalog without infrastructure
- **THEN** it returns grouped declarations, reports unavailable data safely and denies shared access before reading
