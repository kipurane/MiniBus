## ADDED Requirements

### Requirement: Opt-in endpoint startup validation
The Functions adapter SHALL validate declared inbound contracts before hosted consumers start when requested, preserving existing behavior otherwise.

#### Scenario: Missing dependencies or consumers
- **WHEN** serialization, a handler dependency or enabled saga registration is invalid, or a declared command has no consumer
- **THEN** startup fails with a diagnostic identifying the missing service or contract

#### Scenario: Intentional processing paths
- **WHEN** an input is consumed only by a mapped saga or an event is explicitly ignored
- **THEN** validation accepts the input without a regular handler

#### Scenario: Route and identity drift
- **WHEN** a mapped trigger destination disagrees with the declared input, an enabled retry cannot reach a declared queue for that contract, or the effective identity fails to round-trip or match a declared mapping
- **THEN** startup fails before processing

#### Scenario: Durable dispatch ownership
- **WHEN** durable outbox processing is active
- **THEN** validation requires exactly one hosted dispatcher or a declared manual or external owner

#### Scenario: Direct delivery
- **WHEN** no persistence provider is installed and no dispatch owner is requested
- **THEN** validation requires neither SQL nor a dispatcher
