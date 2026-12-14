## ADDED Requirements

### Requirement: Deterministic processor scenarios
An optional testing package SHALL drive the Functions processor through its regular message, transport and settlement interfaces with controlled time and injectable failures.

#### Scenario: Duplicate after failed settlement
- **WHEN** completion fails after inbox commit and the caller delivers the same envelope again
- **THEN** an inbox-enabled scenario records one handler effect and a successful second settlement

#### Scenario: Ordered saga timeout
- **WHEN** a starter requests a relative timeout and the caller advances time and delivers it
- **THEN** the recorded due time follows the scenario clock and the saga can complete

#### Scenario: Transport failure
- **WHEN** an injected send failure triggers delayed retry
- **THEN** the recorded retry uses the scenario clock and failed sends are absent from accepted operations
