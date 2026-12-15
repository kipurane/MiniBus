## ADDED Requirements

### Requirement: Application producers enlist outgoing operations without a delivery
SQL persistence SHALL allow an application to enqueue sends, publications and scheduled messages on its active transaction without an inbox record, direct dispatch or a dispatcher wake-up. The caller SHALL retain ownership of completion and disposal.

#### Scenario: Application commits
- **WHEN** a worker commits business writes and several outgoing operations
- **THEN** the writes and rows persist together with distinct outgoing IDs, producer endpoint, correlation and scheduling metadata and no processed delivery

#### Scenario: Application rolls back
- **WHEN** the application rolls back after enqueueing work
- **THEN** neither the business write nor any outgoing operation persists

#### Scenario: Invalid or cancelled capture
- **WHEN** the transaction is completed, the endpoint is invalid, a schedule lacks a due time or cancellation is already requested
- **THEN** capture fails without inserting a row or completing any active transaction

#### Scenario: Transport accepts a send but acknowledgment fails
- **WHEN** dispatch reports a timeout after recording the outgoing message and the retry becomes eligible
- **THEN** the dispatcher replays the same stored body and outgoing ID and marks the row dispatched on success without repeating the business write
