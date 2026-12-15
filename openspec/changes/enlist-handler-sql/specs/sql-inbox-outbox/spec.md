## ADDED Requirements

### Requirement: Handler SQL commands share the processing transaction
SQL persistence SHALL provide an attempt-scoped command factory bound to the existing transaction during processing after inbox reservation. The transaction owner SHALL retain responsibility for transaction completion.

#### Scenario: Successful delivery and duplicate
- **WHEN** a handler writes business data and a saga schedules an outgoing message, then the delivery repeats
- **THEN** the business row, inbox, saga and outbox commit once and the duplicate skips the handler

#### Scenario: Failure after saga persistence
- **WHEN** an outbox insert fails after business and saga writes in a MiniBus-owned transaction
- **THEN** all four sets of changes roll back and a new attempt can commit them together using a fresh scoped service

#### Scenario: Caller owns the transaction
- **WHEN** a handler writes using a session created for an application transaction
- **THEN** the caller can roll back the handler write together with MiniBus state or commit both

#### Scenario: No active SQL attempt
- **WHEN** a consumer requests a command outside processing, after an attempt ends or with persistence disabled
- **THEN** command creation fails without opening an independent connection

#### Scenario: Another handler fails
- **WHEN** a later handler fails and processing retries immediately
- **THEN** previous business writes roll back and each attempt receives a fresh factory
