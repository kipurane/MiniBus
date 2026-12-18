## ADDED Requirements

### Requirement: Missing saga recovery is configurable for continuing messages
MiniBus SHALL ignore missing state by default and allow individual continuing correlations and custom finders to opt into normal bounded processing recovery without creating saga state.

#### Scenario: An early event precedes the starter
- **WHEN** a continuing event configured for retry has no matching state
- **THEN** invocation fails with a missing saga exception without invoking the saga or committing the delivery
- **AND** a scheduled retry after the starter succeeds can process the event once

#### Scenario: The starter never arrives
- **WHEN** the configured retry budget is exhausted with state still absent
- **THEN** the processor dead-letters the event without scheduling further attempts

#### Scenario: Terminal and timeout deliveries
- **WHEN** a retry-enabled message matches a completed saga or a continuing timeout finds no state
- **THEN** the saga skips the handler without requesting recovery
