## ADDED Requirements

### Requirement: Diagnose duplicate protection

Doctor SHALL distinguish declared inbox use, retention coverage and observed broker duplicate detection in read-only table and JSON reports. Warnings and incomplete evidence SHALL return exit 2 unless an existing failure requires exit 1.

#### Scenario: Mixed endpoints
- **WHEN** endpoints declare enabled, disabled or unknown inbox use
- **THEN** report pass, warning or unavailable respectively by endpoint index independently of retention

#### Scenario: Retry and manual recovery
- **WHEN** the declared maximum interval through retries and manual recovery is compared with inbox retention
- **THEN** equal or longer passes, shorter or invalid fails and absent evidence is unavailable

#### Scenario: Repeated sends
- **WHEN** queue and subscription topic metadata are readable
- **THEN** report enabled detection with its history window or warn when disabled independently of routing checks and explain redelivery limits

#### Scenario: Missing broker evidence
- **WHEN** management settings are missing or reads fail
- **THEN** report unknown detection without inferring disabled, preserve resource errors and continue independent checks without exposing sensitive data
