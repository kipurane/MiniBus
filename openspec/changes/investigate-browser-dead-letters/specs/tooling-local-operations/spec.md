## ADDED Requirements

### Requirement: Browser dead-letter investigation
Tooling Web SHALL offer read-only failure groups for one authorized queue or subscription using the same bounded peek as the timeline comparison.

#### Scenario: Inspect recurring failures
- **WHEN** an operator peeks in the browser
- **THEN** the destination, observation time, size and limit accompany groups by contract and sanitized category with UTC enqueue hours, explicit missing times and up to three representative sequences, delivery counts and available traces
- **AND** only valid trace IDs with a configured safe HTTPS viewer become links
- **AND** the earlier Limit visible data restriction still applies to the ungrouped API and each messages row. Only group representatives may additionally expose delivery count, validated trace ID and its viewer link

#### Scenario: Independent observations
- **WHEN** a sample is empty, partial or full
- **THEN** a separate inventory observation for that destination shows dead-letter depth and time, including measured zero
- **AND** missing or failed inventory leaves depth unknown and preserves the sample

#### Scenario: Protect investigation data
- **WHEN** scope is denied, the selection changes or a peek fails
- **THEN** the existing access, cancellation and sanitized error behavior applies to groups too
- **AND** raw reasons, bodies and arbitrary properties stay hidden
