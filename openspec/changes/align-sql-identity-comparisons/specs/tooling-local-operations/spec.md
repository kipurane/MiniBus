## ADDED Requirements

### Requirement: Exact inbox cursor positions
SQL inbox pages SHALL distinguish every exact endpoint and message key when timestamps tie.

#### Scenario: Text comparison ties
- **WHEN** a caller pages one record at a time through unchanged deliveries with identical timestamps and keys differing by trailing spaces
- **THEN** each pair appears exactly once and the final page has no continuation
