# Spec Delta

## ADDED Requirements

### Requirement: SQL dispatch metrics identify lost claims
MiniBus SHALL record a bounded `claim_lost` operation outcome when the store rejects a transport result and include it once in the batch failure total.

#### Scenario: Late success or failure
- **WHEN** a dispatcher loses ownership before recording a transport success or failure
- **THEN** its operation count and duration indicate claim loss and its batch records a failure without recording a success
- **AND** metric tags exclude row identifiers and claim tokens
