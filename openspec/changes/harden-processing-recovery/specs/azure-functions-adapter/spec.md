# Spec Delta

## ADDED Requirements

### Requirement: Received metadata is validated before business work
The adapter SHALL reject missing or unknown identities, invalid retry metadata and malformed claim-check flags or enabled references as permanent failures before loading payloads or invoking handlers on new deliveries. Committed duplicates SHALL still skip processing.

#### Scenario: Metadata is malformed with retries and auditing enabled
- **WHEN** a message has an unresolved contract, a negative, overflowing or nonnumeric retry count, an invalid claim-check flag or an incomplete enabled reference
- **THEN** the processor performs one attempt without a payload read, handler call or retry schedule and audits the decision before dead-lettering

#### Scenario: Valid reference points to unavailable storage
- **WHEN** reading a valid reference fails transiently
- **THEN** the processor can retry and schedule the original reference according to policy

#### Scenario: Committed duplicate after a contract is retired
- **WHEN** an audited duplicate has an unknown contract, even with malformed retry or reference metadata
- **THEN** it completes as skipped without a payload read or handler invocation and auditing omits any invalid reference

#### Scenario: Inbox unavailable before validation
- **WHEN** opening the inbox fails with delayed retries configured
- **THEN** a valid envelope can be scheduled with its original payload reference while an unknown contract receives permanent recovery

### Requirement: Sensitive application headers stay local to the delivery
The adapter SHALL exclude common authentication and cookie headers and additional configured names case-insensitively from new operations. It SHALL preserve ordinary custom headers and correlation, and exclude inherited exception headers regardless of casing.

#### Scenario: Direct and outbox operations follow a retry
- **WHEN** a handler receives credentials, custom headers and failure metadata and sends, publishes or schedules an operation
- **THEN** the credentials and failure metadata are absent from direct messages and SQL replay while ordinary application headers survive

#### Scenario: Retry of the same delivery
- **WHEN** the handler inspects headers or the processor schedules a retry copy
- **THEN** application headers remain available for the same work
