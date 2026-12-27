## ADDED Requirements

### Requirement: Exact SQL saga keys
SQL SHALL identify a saga by the exact UTF-16 data type and correlation ID.

#### Scenario: Similar saga keys
- **WHEN** multiple keys vary only in case, accents or trailing spaces
- **THEN** creates, loads, updates and concurrency checks address only the matching pair and exact duplicates remain invalid
