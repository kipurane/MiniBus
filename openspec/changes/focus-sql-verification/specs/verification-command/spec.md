## ADDED Requirements

### Requirement: Focused SQL verification

The shared command SHALL run SQL persistence, tooling and SQL-backed acceptance fixtures in isolation without requiring the broker, Azurite or live Azure.

#### Scenario: Focused selection
- **WHEN** a caller supplies a literal test name substring
- **THEN** only matching SQL facts run and an empty or unmatched selection fails before provisioning

#### Scenario: Required results
- **WHEN** a required case is missing, skipped or failed
- **THEN** verification fails and reports available counts and exclusions when reporting is enabled

#### Scenario: Isolation
- **WHEN** startup or tests fail, are cancelled or finish normally
- **THEN** the runner tears down its own project and preserves existing services
