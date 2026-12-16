## ADDED Requirements

### Requirement: Current browser results
The UI SHALL accept data and errors only from the latest request for each of the list and timeline.

#### Scenario: Navigate between lists
- **WHEN** a developer changes views, even returning to an earlier view
- **THEN** previous rows, details and list errors clear immediately and late successes or failures cannot replace the current result

#### Scenario: Competing timelines
- **WHEN** a developer submits another nonblank correlation, including the same ID again
- **THEN** previous timeline data and errors clear and only the latest submission can display data or an error independently of list navigation

#### Scenario: Shared message ID
- **WHEN** two endpoints process the same message ID
- **THEN** the inbox identifies each row by endpoint and message ID and selecting either shows its own details
