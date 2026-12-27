## ADDED Requirements

### Requirement: Exact inbox keys
SQL SHALL compare endpoint and logical ID by their UTF-16 bytes, consistently with scoped dispatch.

#### Scenario: Distinct and repeated inputs
- **WHEN** inputs differ in case, accents or trailing spaces under sensitive or insensitive collations
- **THEN** each distinct pair runs business work once and only an exact repeat is suppressed

#### Scenario: Upgrade from 005
- **WHEN** the application applies migration 006 twice to an existing schema
- **THEN** existing reservations survive and schema checks require the new keys
