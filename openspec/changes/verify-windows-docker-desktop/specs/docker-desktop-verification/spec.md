## Purpose

Provide repeatable evidence of isolated integration on Docker Desktop alongside existing Billing services.

## ADDED Requirements

### Requirement: Check Desktop integration isolation
The runner SHALL offer an isolated Docker Desktop check requiring Linux containers, the existing required test cases and verified teardown.

#### Scenario: Missing baseline
- **WHEN** the runtime is incompatible or shared Billing is unavailable
- **THEN** the check fails before Compose startup

#### Scenario: Healthy run
- **WHEN** all required cases pass and teardown succeeds
- **THEN** success requires no remaining Compose project containers, networks or volumes and the same ready shared containers without restart

#### Scenario: Incomplete verification
- **WHEN** a required case is missing or skipped, a cleanup probe fails or shared Billing changes
- **THEN** the run fails and teardown verification preserves any earlier test failure
