## ADDED Requirements

### Requirement: Local message journeys
Tooling Web SHALL combine a submitted local SQL timeline with bounded, explicitly selected processing evidence without uploading it or inferring business success from transport evidence.

#### Scenario: Inspect related messages
- **WHEN** a local operator attaches an identified diagnostics export matching the submitted message or correlation
- **THEN** the view shows timestamped endpoint events, causal branches, retries, settlement outcomes and possible replay alongside SQL evidence and its limits
- **AND** it flags reused or ambiguous IDs, missing parents and incomplete evidence

#### Scenario: Restrict the comparison
- **WHEN** input is oversized, malformed, aliased or mismatched, another lookup starts or the operator changes views
- **THEN** the previous comparison clears and invalid input cannot supply events
- **AND** late reads cannot restore the cleared report and shared sessions have no import control

#### Scenario: Compare a Showcase recovery
- **WHEN** a presenter exports the selected order during an outage and again after recovery
- **THEN** Tooling shows the failed attempts, original and replay IDs, acknowledgement and settlement evidence and the transition from zero to one confirmed reservation with unchanged Billing effects

#### Scenario: Inspect a command before consumer processing
- **WHEN** a submitted message ID exactly matches a Showcase command or replay ID with no corresponding Inventory attempt
- **THEN** the matching snapshot remains inspectable with the available send and settlement evidence and no inferred reservation
