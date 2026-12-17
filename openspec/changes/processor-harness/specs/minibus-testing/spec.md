## ADDED Requirements

### Requirement: In-process processor scenarios
A separate testing package SHALL drive the Functions processor with recorded transport and settlement, controllable time, explicit replay and injectable failures.

#### Scenario: Duplicate after commit
- **WHEN** a test delivers the same envelope twice with the test inbox enabled
- **THEN** both deliveries complete and only one invokes the handler and dispatches messages

#### Scenario: Transport failure
- **WHEN** a send fails and delayed recovery is configured
- **THEN** the test observes the failed attempt and scheduled retry at the configured clock deadline and can deliver the retry

#### Scenario: Settlement failure
- **WHEN** completion fails after handling
- **THEN** the test observes the failure without another handler invocation or a successful settlement

#### Scenario: Ordered saga
- **WHEN** a test starts a saga, advances time and delivers a relative timeout
- **THEN** the timeout sees the saved state and a late copy after completion has no effect

#### Scenario: Exhausted failure
- **WHEN** processing exhausts retries
- **THEN** the test can inspect the dead-letter reason and description
