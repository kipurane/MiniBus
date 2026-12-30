## ADDED Requirements

### Requirement: Billing consumes scheduled payment timeouts
The Billing sample SHALL process billing-timeouts through a generated manual-settlement trigger with worker receive and retry rights scoped to the queue.

#### Scenario: Deadline arrives
- **WHEN** SQL outbox dispatch schedules the seven-day payment timeout and the broker delivers it
- **THEN** Billing marks only the matching active invoice saga timed out and complete and settles the message

#### Scenario: No active match
- **WHEN** Billing receives a duplicate, a timeout for a completed invoice or an unknown invoice
- **THEN** it settles without creating or changing saga state or scheduling further work

#### Scenario: Timeout requires delayed retry
- **WHEN** Billing schedules a delayed retry for a failed payment timeout
- **THEN** the worker sends it back to billing-timeouts
