# Spec Delta

## ADDED Requirements

### Requirement: Service Bus entity inspection
MiniBus tooling SHALL provide read-only CLI commands to list queues, topics, and subscriptions within a named topic in a configured Azure Service Bus namespace. Queue and subscription results SHALL report active and dead-letter message counts when the broker supplies them.

#### Scenario: Counts are available
- **WHEN** the caller lists queues or subscriptions and the broker returns active and dead-letter counts
- **THEN** each result identifies the entity and includes both reported counts, including zero when reported by the broker

#### Scenario: Counts are unavailable
- **WHEN** the broker allows entity discovery but does not supply runtime counts
- **THEN** the CLI lists the discovered entities and marks their counts as unavailable

#### Scenario: Topics are listed
- **WHEN** the caller lists topics
- **THEN** the CLI identifies each topic and leaves active and dead-letter message counts to its individual subscriptions

### Requirement: Bounded Service Bus dead-letter peek
MiniBus tooling SHALL provide a CLI command that peeks at a bounded number of messages in the DLQ of one explicitly named queue or topic subscription. The command SHALL leave broker entities and messages untouched, including their lock and settlement state.

#### Scenario: A single destination is selected
- **WHEN** the caller specifies a queue or both a topic and subscription
- **THEN** the CLI peeks only at that destination's DLQ and returns at most the requested number of records

#### Scenario: Peek bounds are validated
- **WHEN** the caller omits the limit or supplies one between 1 and 100
- **THEN** the CLI uses a default of 20 or the supplied limit, respectively

#### Scenario: Destination or limit is invalid
- **WHEN** the caller supplies conflicting or incomplete destination arguments or a limit outside the accepted range
- **THEN** the command fails before contacting the broker

#### Scenario: Repeated peek leaves the message available
- **WHEN** the caller peeks twice at the same DLQ containing a message and no other client changes that DLQ
- **THEN** the message remains available to both invocations without changing its settlement state

### Requirement: Service Bus CLI configuration and diagnostics
MiniBus tooling SHALL enable broker inspection through explicit Service Bus configuration independent of SQL. The CLI SHALL distinguish unavailable or unsuccessful inspection from a successful empty result.

#### Scenario: Broker and SQL configuration are independent
- **WHEN** the caller runs a broker command with only the relevant Service Bus settings or a SQL command with only its existing SQL settings
- **THEN** each command uses its own provider without requiring the other provider's settings

#### Scenario: Inspection cannot proceed
- **WHEN** the required settings are absent, access is denied, the target or operation is unavailable, or the broker cannot be reached
- **THEN** the CLI returns a nonzero exit code and a diagnostic that identifies the applicable failure without exposing credentials or raw service exceptions

#### Scenario: Inspection has no results
- **WHEN** the broker successfully returns an empty entity list or an empty DLQ
- **THEN** the CLI reports a successful empty result

### Requirement: Service Bus inspection output
MiniBus tooling SHALL support compact tables and JSON over shared broker read models. Peek output SHALL be limited to selected operational metadata.

#### Scenario: Peek output is rendered
- **WHEN** the CLI renders a peek result in either format
- **THEN** it includes the message ID, correlation ID when present, enqueue time, sequence number, and MiniBus message identity when present
- **AND** it omits payload bodies, claim-check references, arbitrary application properties, free-form dead-letter diagnostics, and credentials
