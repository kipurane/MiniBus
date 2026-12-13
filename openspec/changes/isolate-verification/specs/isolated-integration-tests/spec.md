## Purpose

Run local integration checks while preserving developer services and their data.

## ADDED Requirements

### Requirement: Disposable integration stack
The runner SHALL offer isolated focused and solution verification with live Azure disabled.

#### Scenario: Developer stack running
- **WHEN** an accepted isolated run starts alongside active Billing consumers
- **THEN** it uses unique containers and networks and free host ports
- **AND** tests use only those endpoints after service mapping, health and topology checks

#### Scenario: Startup blocked
- **WHEN** acceptance is absent or readiness times out
- **THEN** verification fails before tests run

#### Scenario: Run ends
- **WHEN** startup or tests fail, succeed or receive an interrupt or termination request
- **THEN** cleanup targets only the run's disposable resources and cleanup failures are reported

#### Scenario: Shared run
- **WHEN** isolation is omitted
- **THEN** the existing shared stack remains reusable
