## ADDED Requirements

### Requirement: Compare concurrent Blob payload readers
The local evaluation SHALL measure concurrent buffered claim-check and streaming reads through equivalent JSON materialization and demonstrate ownership of interrupted streams.

#### Scenario: Concurrent reads
- **WHEN** each mode reads the same workload on Azurite
- **THEN** it validates the decoded contents, reports sampled peak process memory and read latency, and removes its own container

#### Scenario: Interrupted read and retry
- **WHEN** a caller cancels after partial consumption
- **THEN** cancellation propagates, the caller disposes the stream and a fresh stream reads the original bytes from offset zero with unchanged expiry
- **AND** disposal leaves the payload available until explicit deletion, after which reopening reports missing data
