## ADDED Requirements

### Requirement: Commands need a consumer
The processor SHALL treat a resolved command with neither an invoked handler nor an enabled saga mapping as a permanent failure before commit.

#### Scenario: Misrouted command
- **WHEN** an unhandled command arrives with retries enabled
- **THEN** dead-letter without retry or commit, or propagate without settlement actions

#### Scenario: Intentional non-handler paths
- **WHEN** a duplicate, saga-only command or unhandled event arrives
- **THEN** preserve duplicate skips, saga processing and event behavior respectively

### Requirement: Stable correlation on delivery
The processor SHALL use the first nonblank correlation header, broker correlation or logical message ID across processing and audit.

#### Scenario: Audit without explicit correlation
- **WHEN** a message with an ID but no correlation is processed and redelivered
- **THEN** both deliveries audit and settle with consistent correlation and the retained inbox prevents repeated work
