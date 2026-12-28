## ADDED Requirements

### Requirement: Cross-process delivery recovery
MiniBus SHALL provide an isolated local check using separate processes sharing SQL Server and the Service Bus emulator.

#### Scenario: Duplicate processing across crashes
- **WHEN** a worker dies before commit with another worker blocked on its inbox key and the successor dies after commit before settlement
- **THEN** redelivery completes both inputs with exactly one committed inbox key, business effect and outgoing operation

#### Scenario: Saga contention
- **WHEN** two workers observe the same missing saga or load the same existing version and both attempt writes
- **THEN** one succeeds and one conflicts in each round, and reloading and retrying preserves all effects and advances the version

#### Scenario: Dispatch recovery
- **WHEN** one dispatcher pauses after broker acceptance and another tries the same work before and after worker loss and claim expiry
- **THEN** the live claim excludes dispatch, only one of two competing dispatchers reclaims the expired row and replays the stored ID, both deliveries settle with one downstream effect and no work remains pending
