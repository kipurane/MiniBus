## Purpose

Find declared endpoints locally and assess processing during an observed interval.

## ADDED Requirements

### Requirement: Search declared endpoints
The local directory SHALL combine case-insensitive substring search on endpoint or owner with exact context, tag and processing health filters.

#### Scenario: Refine a result
- **WHEN** filters are combined and the layout changes
- **THEN** both layouts retain matching entries and filters, including a distinct missing-context choice, and clearing restores all declarations after an empty result

### Requirement: Independent processing evidence
Local Tooling Web SHALL associate optional activity with exact environment and endpoint pairs and report source, UTC interval and truncation.

#### Scenario: Compare processing
- **WHEN** a window includes successful, failed, inactive or truncated samples
- **THEN** show counts and distinguish failures, active without failures, measured inactivity and incomplete evidence without claiming current availability

#### Scenario: Missing evidence
- **WHEN** a pair is absent or the source is missing, pending, malformed or unreadable
- **THEN** declarations remain browsable without inferring inactivity or exposing raw errors, and unknown endpoints can be selected independently

#### Scenario: Shared access
- **WHEN** a shared administrator requests activity
- **THEN** access is denied before reading configuration for the file
