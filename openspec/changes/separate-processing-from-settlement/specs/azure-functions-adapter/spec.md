## ADDED Requirements

### Requirement: Settlement errors leave the invocation
MiniBus SHALL propagate settlement failures to the caller without running recoverability, repeating processing or attempting another settlement in that invocation. Configured audit writes MUST still precede settlement.

#### Scenario: Completion times out or the message lock is lost
- **WHEN** a handler succeeds on its first attempt and completion times out or reports lock loss with retries available
- **THEN** the caller receives the original exception after one handler invocation and one completion attempt
- **AND** no retry copy or dead-letter is requested

#### Scenario: Duplicate or delayed copy
- **WHEN** completion fails after skipping a duplicate or scheduling a delayed retry
- **THEN** the error propagates without repeating the skip, audit or schedule operation

#### Scenario: Dead-letter fails
- **WHEN** the broker rejects dead-letter settlement after processing retries are exhausted
- **THEN** the error propagates without another settlement or a confirmed dead-letter outcome

#### Scenario: Caller cancels
- **WHEN** the caller requests cancellation during settlement
- **THEN** cancellation propagates without any retry or alternative settlement

#### Scenario: Audit prevents settlement
- **WHEN** a configured audit fails after processing
- **THEN** the audit error propagates without settlement, retry or a successful attempt outcome

### Requirement: MiniBus wrappers explicitly own settlement
MiniBus SHALL set `AutoCompleteMessages = false` on Service Bus triggers that delegate settlement to MiniBus in generated wrappers, the starter template and sample apps.

#### Scenario: Host binds generated triggers
- **WHEN** the generator emits queue and topic subscription wrappers
- **THEN** both disable automatic completion and pass message actions to the processor

#### Scenario: Host binds manual triggers
- **WHEN** the Functions host loads the starter, Billing or Inventory Service Bus functions
- **THEN** the trigger bindings disable automatic completion and MiniBus owns settlement
