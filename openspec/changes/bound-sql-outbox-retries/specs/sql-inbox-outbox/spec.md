# Spec Delta

## MODIFIED Requirements

### Requirement: Outbox dispatch state is durable
MiniBus SQL persistence SHALL durably record dispatch success and failure metadata for outbox operations, including the next retry time or quarantine time on failure.

#### Scenario: Dispatch succeeds
- **WHEN** an outbox operation is dispatched successfully
- **THEN** MiniBus marks the operation as dispatched with a dispatched timestamp and clears the claim, error and retry time

#### Scenario: Dispatch fails
- **WHEN** decoding or dispatching a claimed operation fails below the configured attempt limit
- **THEN** MiniBus records attempt metadata and last error details and defers the operation until its next retry time

#### Scenario: Attempt limit reached
- **WHEN** decoding or dispatching fails at or above the configured attempt limit
- **THEN** MiniBus releases the claim, records the error and quarantine time and stops automatically claiming the operation
- **AND** the undispatched operation and its outgoing identity remain inspectable under the existing retention policy

### Requirement: Outbox claim recovery is configurable
MiniBus SQL persistence SHALL make abandoned outbox claims eligible for retry after a configured claim lease duration.

#### Scenario: Claimed operation lease expires
- **WHEN** an outbox row is claimed but not marked dispatched or failed before the configured claim lease duration expires
- **THEN** a later dispatch cycle can claim the row again

#### Scenario: Claimed operation lease has not expired
- **WHEN** an outbox row is claimed and the configured claim lease duration has not elapsed
- **THEN** concurrent dispatch cycles do not claim the row

#### Scenario: Dispatch failure clears claim
- **WHEN** dispatching a claimed outbox operation fails and MiniBus records failure metadata
- **THEN** MiniBus clears the claim and applies the retry delay or quarantine independently of lease expiry

## ADDED Requirements

### Requirement: Failed SQL outbox rows yield to waiting operations
MiniBus SHALL apply configurable positive per-row backoff and an attempt limit to recorded failures and give already waiting work priority over newly due retries.

#### Scenario: A whole batch fails
- **WHEN** the oldest batch fails and a valid operation was already waiting behind it
- **THEN** the next claim can dispatch the valid operation even with batch size one or after the retry time passes

#### Scenario: Retry becomes due
- **WHEN** a deferred operation reaches its retry time
- **THEN** a later claim can retry it with the original outgoing identity
- **AND** another failure increases the delay up to a cap or quarantines the row at the limit

#### Scenario: Invalid policy
- **WHEN** a dispatcher configures a nonpositive delay or attempt limit or a delay outside the supported range
- **THEN** the store rejects the policy before claiming work

#### Scenario: Upgrade preserves existing operations
- **WHEN** the application upgrades an existing SQL outbox
- **THEN** pending rows without retry metadata remain eligible under the existing lease rules and retain their attempt history
