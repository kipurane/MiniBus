## ADDED Requirements

### Requirement: Offline processing diagnostics
MiniBus SHALL correlate bounded local structured processing logs and optional SQL outbox exports in a read-only CLI without requiring provider connections.

#### Scenario: Investigate one workflow
- **WHEN** an operator selects a message, correlation, causation, trace or saga ID
- **THEN** the CLI shows related producer, SQL dispatch and consumer evidence in timestamp order with recorded attempts, retries and configurable trace links

#### Scenario: Partial history
- **WHEN** logs are malformed, SQL evidence is absent, a referenced message is missing or no events match
- **THEN** the result marks gaps and does not infer successful delivery or invent earlier replay times

#### Scenario: Protect diagnostic data
- **WHEN** the operator reads diagnostics
- **THEN** business identifiers require explicit opt-in and bodies, exception text and arbitrary log properties stay excluded

#### Scenario: Reject unsafe input
- **WHEN** a requested file is unavailable, oversized or an option is invalid
- **THEN** the command fails without printing file content or credentials
