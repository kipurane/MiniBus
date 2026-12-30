## ADDED Requirements

### Requirement: Billing consumes scheduled payment timeouts

Billing SHALL process InvoicePaymentTimeout through its generated manual-settlement worker and existing invoice saga.

#### Scenario: Worker receives and retries timeouts
- **WHEN** Billing is deployed
- **THEN** one ServiceBus trigger receives billing-timeouts with scoped worker permissions and delayed retries target that queue

#### Scenario: Payment deadline arrives
- **WHEN** the SQL dispatcher schedules a payment timeout and Service Bus delivers it
- **THEN** Billing settles the message and marks only the matching active invoice timed out and complete
- **AND** the normal deadline remains seven days

#### Scenario: Duplicate or unmatched delivery
- **WHEN** the same delivery recurs or a timeout targets a completed or unknown invoice
- **THEN** Billing acknowledges it without creating or changing saga state or emitting additional work
