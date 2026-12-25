## ADDED Requirements

### Requirement: Grouped dead-letter inspection
The CLI SHALL report a bounded queue or topic/subscription peek by endpoint, sanitized reason and message identity without settlement or changes to existing peek output.

#### Scenario: Investigate repeated failures
- **WHEN** an operator requests groups in table or JSON format
- **THEN** the report shows observation time, sampled count and limit, enqueue range and hourly distribution, available delivery counts, representative sequences, troubleshooting links and optional HTTPS links for valid traces
- **AND** even short and empty samples are identified as samples with unknown total

#### Scenario: Untrusted or incomplete metadata
- **WHEN** a reason is unrecognized or metadata is unavailable
- **THEN** unknowns are explicit and raw reasons, descriptions, payloads, business IDs and arbitrary headers stay hidden

#### Scenario: Invalid request or broker failure
- **WHEN** the target, bound or viewer URL is invalid or the peek fails
- **THEN** the CLI fails without emitting a successful report or disclosing provider details
