## ADDED Requirements

### Requirement: Independently versioned worker rehearsal
The acceptance suite SHALL exercise two separately built worker versions on the same MiniBus runtime and check their SQL saga identity before deployment.

#### Scenario: Check compatibility offline
- **WHEN** the worker registrations are compared with the released assembly-qualified saga data key
- **THEN** both compatible versions pass and a version-only mismatch blocks rollout before any database or broker access

#### Scenario: Upgrade and reverse with pending work
- **WHEN** the newer worker drains older operations, both versions process invoices and the older worker takes over pending operations after rollback
- **THEN** the original saga IDs survive, balances advance from one to three to seven and all four operations dispatch
- **AND** cross-version redeliveries add no invoice, saga, inbox or outbox effects
