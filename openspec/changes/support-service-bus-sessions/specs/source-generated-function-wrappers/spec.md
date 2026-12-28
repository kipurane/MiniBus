## ADDED Requirements

### Requirement: Optional session listeners
Queue and topic declarations SHALL accept IsSessionsEnabled and default to ordinary triggers.

#### Scenario: Opt in
- **WHEN** a declaration enables sessions
- **THEN** its generated trigger enables sessions and retains manual completion

#### Scenario: Existing wrappers
- **WHEN** the setting is omitted
- **THEN** trigger metadata remains unchanged

#### Scenario: Mixed worker
- **WHEN** a packaged generator consumer combines session declarations and a manual function
- **THEN** worker discovery SHALL expose all three functions and use an executor supporting the generated methods
