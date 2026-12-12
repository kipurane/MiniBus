## ADDED Requirements

### Requirement: Processor persistence switches select a consistent mode
The adapter SHALL validate persistence switches during registration and direct processor construction and keep that mode for the processor lifetime.

#### Scenario: Outbox requires inbox
- **WHEN** EnableInbox is false and EnableOutbox is true
- **THEN** configuration fails with both switch names before opening a session, handling, retrying or settling a message

#### Scenario: Direct processing
- **WHEN** both switches are disabled or a valid mode has no session factory
- **THEN** each delivery invokes handlers and dispatches outgoing operations directly without opening a processing session
- **AND** enabled sagas use the independently configured saga store

#### Scenario: Duplicate in either inbox mode
- **WHEN** a session factory is registered and the inbox is enabled
- **THEN** a committed duplicate skips handlers and sagas and completes when settlement is requested
- **AND** the original delivery captures outgoing operations only if the outbox is enabled

#### Scenario: Inbox-only saga timeout
- **WHEN** a saga schedules a timeout with an active inbox session and the outbox disabled
- **THEN** the saga state uses the session and the timeout is scheduled directly
