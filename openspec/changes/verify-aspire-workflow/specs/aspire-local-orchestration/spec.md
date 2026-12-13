## ADDED Requirements

### Requirement: Isolated Aspire workflow verification
MiniBus SHALL offer bounded local verification of the running reference workflow without live Azure or changes to shared developer resources.

#### Scenario: Isolated startup
- **WHEN** a developer runs verification with license acceptance
- **THEN** a fresh AppHost uses private resources and distinct ports and verifies Dashboard, infrastructure, completed schema setup, three Functions hosts and SQL tooling before seeding

#### Scenario: One invoice completes the workflow
- **WHEN** the verifier seeds Billing once
- **THEN** it requires that message in the inbox, dispatched event and commands, the invoice saga, its dispatched timeout and the matching Inventory reservation

#### Scenario: Bounded failure
- **WHEN** prerequisites are missing, a process exits or a required effect fails to appear
- **THEN** the command exits unsuccessfully with sanitized diagnostics identifying the failed stage

#### Scenario: Teardown
- **WHEN** the verifier succeeds, fails or receives a termination request
- **THEN** it shuts down its own resources and reports incomplete cleanup
