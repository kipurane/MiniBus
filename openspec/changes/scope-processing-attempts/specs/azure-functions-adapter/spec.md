# Spec Delta

## ADDED Requirements

### Requirement: Each processing attempt owns an asynchronous service scope

The processor SHALL use a fresh DI scope for runtime service resolution on each attempt with or without settlement and await its disposal before retrying or returning.

#### Scenario: Concurrent deliveries
- **WHEN** two deliveries overlap on one processor with scope validation enabled
- **THEN** each uses independent scoped dependencies and releases them on completion

#### Scenario: Shared services within an attempt
- **WHEN** a handler and registered saga depend on the same scoped service
- **THEN** both receive the same instance for that attempt

#### Scenario: Immediate retry
- **WHEN** a failed attempt is retried immediately
- **THEN** asynchronous cleanup finishes before the retry uses a new instance

#### Scenario: Cancellation or propagated failure
- **WHEN** processing exits through caller cancellation or an unhandled exception
- **THEN** the processor awaits scoped cleanup and propagates the error

#### Scenario: Disposal failure
- **WHEN** a scoped service fails during disposal after completion
- **THEN** the error propagates without repeating the handler or settlement

#### Scenario: Processing and disposal both fail
- **WHEN** scope disposal fails while an exception or caller cancellation is propagating
- **THEN** the original exception propagates and the cleanup error is logged separately

#### Scenario: Cleanup prevents a successful outcome or immediate retry
- **WHEN** disposal fails after settlement or before a planned immediate retry
- **THEN** the processor records one failed attempt without reporting completion or an immediate retry
- **AND** completed settlement operations retain their independent result
