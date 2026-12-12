# Spec Delta

## ADDED Requirements

### Requirement: Delayed retries retain the first inbox key
MiniBus SHALL preserve the logical message ID used by the first inbox lookup in `MiniBus.OriginalMessageId` across delayed retries, including after immediate attempts.

#### Scenario: Application ID differs from broker ID
- **WHEN** a delivery with a nonblank MiniBus message ID and a different broker ID needs a delayed retry
- **THEN** the retry retains the MiniBus ID as its original inbox ID

#### Scenario: A retry fails again
- **WHEN** a delivery already has a nonblank original ID
- **THEN** every later attempt uses that original ID under the same endpoint
- **AND** a committed inbox entry prevents repeated business processing on redelivery

#### Scenario: Broker ID only
- **WHEN** a delivery has neither a usable original ID nor a usable MiniBus ID
- **THEN** the retry uses the first received broker ID as the original ID
