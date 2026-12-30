## ADDED Requirements

### Requirement: Processing observation freshness
The health CLI and web API SHALL flag processing observations older than five minutes at snapshot time, independently of SQL availability and exporter-supplied flags.

#### Scenario: Export stalls while SQL is unavailable
- **WHEN** a valid export is older than five minutes and SQL fails
- **THEN** processing includes isStale true, its original timestamp and counts, SQL is null and the dashboard warns that the counts are historical

#### Scenario: Export disappears and recovers
- **WHEN** the export becomes unreadable and then a valid export at most five minutes old arrives
- **THEN** the first refresh shows processing unavailable and the next reports isStale false with current counts and no stale warning
- **AND** available SQL observations remain visible throughout
