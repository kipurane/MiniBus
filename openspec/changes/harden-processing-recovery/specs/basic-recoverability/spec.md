# Spec Delta

## MODIFIED Requirements

### Requirement: Recoverability decision model is transport independent
MiniBus.Core SHALL define a recoverability decision model that represents immediate retry, delayed retry, dead-letter, and propagation outcomes without referencing Azure Service Bus or Azure Functions APIs.

#### Scenario: Immediate retry decision is produced
- **WHEN** a retryable failure occurs below the immediate retry limit with any shared budget available
- **THEN** the decision model returns an immediate retry decision

#### Scenario: Delayed retry decision is produced
- **WHEN** a retryable failure occurs, immediate retries are exhausted or limited, and a configured delayed retry remains
- **THEN** the decision model returns a delayed retry decision with the next delay

#### Scenario: Dead-letter decision is produced
- **WHEN** processing fails and both immediate and delayed retries are exhausted with dead-lettering enabled
- **THEN** the decision model returns a dead-letter decision

### Requirement: Retry metadata is stored in MiniBus headers
MiniBus SHALL store retry state and failure metadata in MiniBus headers rather than message bodies or transport-only delivery counters.

#### Scenario: Retry headers are written after failure
- **WHEN** a processing failure is handled by recoverability
- **THEN** headers include immediate attempt, delayed attempt, maximum immediate attempts, maximum delayed attempts, exception type, and exception message values subject to configured redaction

#### Scenario: Original message id is recorded
- **WHEN** a message enters recoverability and `MiniBus.OriginalMessageId` is missing
- **THEN** MiniBus sets `MiniBus.OriginalMessageId` from the first received message id

### Requirement: Dead-letter occurs only after retries are exhausted
The Azure Functions adapter SHALL dead-letter a failed Service Bus message only after the applicable retry policy is exhausted. Permanent failures have zero eligible retries.

#### Scenario: Message is not dead-lettered while immediate retries remain
- **WHEN** a retryable handler failure has an eligible immediate retry
- **THEN** MiniBus does not dead-letter the received message

#### Scenario: Message is not dead-lettered while delayed retries remain
- **WHEN** a retryable handler failure occurs after immediate retries are exhausted or limited and a delayed retry remains
- **THEN** MiniBus schedules the delayed retry and does not dead-letter the received message

#### Scenario: Message is dead-lettered after all retries are exhausted
- **WHEN** a handler fails and no immediate or delayed retries remain
- **THEN** MiniBus dead-letters the received Service Bus message

### Requirement: Dead-letter diagnostics describe retry exhaustion
MiniBus SHALL use a useful dead-letter reason and bounded description when retries are exhausted.

#### Scenario: Dead-letter reason identifies retry exhaustion
- **WHEN** MiniBus dead-letters a message because all retries are exhausted
- **THEN** the dead-letter reason indicates MiniBus retries were exhausted

#### Scenario: Dead-letter description includes failure context
- **WHEN** MiniBus dead-letters a message because retries are exhausted
- **THEN** the dead-letter description includes the exception type, exception message subject to redaction, immediate attempt, delayed attempt, retry limits, and original message id when available

### Requirement: Original exception information is preserved
MiniBus SHALL preserve the original processing exception through recoverability decisions and no-settlement processing.

#### Scenario: No-settlement processing propagates original handler exception
- **WHEN** the no-settlement processor overload handles a message whose handler throws
- **THEN** the original handler exception is propagated to the caller

#### Scenario: Settlement processing records original exception metadata
- **WHEN** settlement-enabled processing handles a failure through delayed retry or dead-letter
- **THEN** retry headers and dead-letter diagnostics use the original exception type and message subject to redaction

## ADDED Requirements

### Requirement: Permanent failures bypass both retry tiers
MiniBus SHALL treat invalid retry counters, unresolved message types, invalid claim-check references and explicitly marked permanent application exceptions as permanent. Missing counters SHALL default to zero. Present counters and limits SHALL be nonnegative decimal integers within Int32 range.

#### Scenario: Permanent failure under a retry policy
- **WHEN** a permanent failure occurs with settlement and dead-lettering enabled
- **THEN** MiniBus selects dead-letter with a distinct permanent reason without consuming retries

#### Scenario: Propagation is required
- **WHEN** a permanent failure occurs without settlement actions or with dead-lettering disabled
- **THEN** the original exception propagates without scheduling or settlement

### Requirement: Shared immediate retry budget
MiniBus SHALL optionally cap immediate retries across deliveries per budget instance in a fixed time window. Without a budget the existing per-message limits SHALL apply.

#### Scenario: Concurrent failures during an outage
- **WHEN** concurrent retryable deliveries exceed the budget
- **THEN** only the allowed number receive immediate retries and remaining failures use the next configured delay or the exhausted policy
- **AND** the budget becomes available again in the next window

#### Scenario: Delay list runs out
- **WHEN** a dependency remains unavailable on the final delayed attempt and the immediate budget is depleted
- **THEN** recovery terminates without resetting the delayed count or creating further copies

### Requirement: Exception text can be redacted
MiniBus SHALL allow suppression of exception messages in retry headers, dead-letter descriptions and processor diagnostics while retaining exception type and the original exception for propagation.

#### Scenario: Failure contains a secret
- **WHEN** exception redaction is enabled and a handler fails
- **THEN** retry copies, audit metadata, processor logs and traces and dead-letter descriptions omit the exception text

#### Scenario: Failure propagates with redaction enabled
- **WHEN** a redacting endpoint propagates a dependency failure
- **THEN** the caller receives the original exception and processor logs and trace status omit its message
