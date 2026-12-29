## Purpose

Compare independent message delivery strategies before changing receiver settings.

## ADDED Requirements

### Requirement: Compare receiver limits with manual settlement
The emulator evaluation SHALL compare identical independent workloads at receive limits one and four through MiniBusProcessor, reporting actual group sizes, elapsed time and minimum remaining lock after settlement.

#### Scenario: Mixed results
- **WHEN** a group contains healthy work, an immediate retry that succeeds and a permanent failure
- **THEN** each attempt uses a fresh scope, only the permanent failure reaches the dead-letter queue and all healthy and recovered messages complete individually
- **AND** single receives produce the same outcomes

#### Scenario: Lock budget
- **WHEN** messages wait behind earlier attempts without renewal
- **THEN** the evaluation verifies positive remaining lock through each settlement and documents when the budget rules out batching

#### Scenario: Partial receives
- **WHEN** no single receive includes all three outcomes in a grouped pass
- **THEN** the evaluation verifies and drains that pass before trying fresh messages, allowing at most three grouped passes
- **AND** processing or settlement errors propagate immediately
