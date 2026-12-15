# Spec Delta

## ADDED Requirements

### Requirement: Endpoint-specific SQL outbox claims

The built-in SQL store SHALL optionally restrict claims to the exact producing endpoint before applying the batch limit or updating attempts.

#### Scenario: Different routes share a schema
- **WHEN** a scoped dispatcher polls with older rows belonging to another endpoint
- **THEN** only matching operations consume the batch and reach its transport
- **AND** other rows retain their claim, error and attempt state for their own dispatcher

#### Scenario: Retry and recovery
- **WHEN** a retry becomes due or a lease expires
- **THEN** the same endpoint restriction applies to reclaiming that operation

#### Scenario: Unconfigured scope
- **WHEN** the endpoint option is null
- **THEN** eligible rows from all endpoints remain claimable

#### Scenario: Invalid scope
- **WHEN** a configured endpoint is blank or exceeds 200 UTF-16 code units
- **THEN** store construction fails before any claim
