## Purpose

Help operators evaluate duplicate risk before recovering a quarantined outgoing operation.

## ADDED Requirements

### Requirement: Read-only duplicate risk preview
Local tooling SHALL show broker acceptance, receiver processing and business effects independently, with source and time for confirmations and an unconditional duplicate warning.

#### Scenario: Crash after acceptance
- **WHEN** a selected quarantined row has no dispatch timestamp but matching broker evidence
- **THEN** show acceptance without inferring processing or effects and leave dispatch state unchanged

#### Scenario: Mixed subscribers and expired history
- **WHEN** authorized receivers have a mix of exact, absent, expired or inaccessible inbox evidence
- **THEN** check each receiver by stored outgoing ID, show only verified commits and keep independent effects visible even without inbox history

#### Scenario: Unknown scope
- **WHEN** evidence is missing, invalid or mismatched
- **THEN** show unknown without implying replay safety or exposing unrelated receivers

#### Scenario: Access and selection
- **WHEN** a shared user requests a preview or a row has left quarantine
- **THEN** withhold evidence and clear stale results on selection changes
