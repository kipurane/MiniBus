## ADDED Requirements

### Requirement: Published generated Billing worker
Billing SHALL publish generated functions for both inputs and retain separate timer ownership.

#### Scenario: Publish both hosts
- **WHEN** Billing and its dispatcher are published
- **THEN** Billing exposes exactly one generated BillingInput queue trigger and one generated BillingEvents subscription trigger with automatic completion disabled
- **AND** only the dispatcher exposes the scheduled drain

#### Scenario: Recover and drain on isolated services
- **WHEN** the published SQL worker retries a transient failure and receives a duplicate after commit
- **THEN** both deliveries settle with one committed set of three pending operations
- **AND** starting one scheduled dispatcher drains them, the subscription settles and commits its saga and the timeout is dispatched
- **AND** receipt and Inventory commands are reported separately from downstream processing
