## ADDED Requirements

### Requirement: Exact SQL investigation
SQL lists and timelines SHALL match endpoint, message and correlation identifiers exactly wherever supported regardless of database collation.

#### Scenario: Paged investigation
- **WHEN** IDs differ by case, accents or trailing spaces
- **THEN** pages include only exact matches across inbox, outbox and saga queries, including incoming and outgoing IDs and legacy inbox correlation headers

#### Scenario: Related fragments
- **WHEN** the caller requests a message or correlation timeline
- **THEN** each source uses exact matches including inferred saga correlation
