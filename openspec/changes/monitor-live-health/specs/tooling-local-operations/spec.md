## ADDED Requirements

### Requirement: Live health monitoring
The local Health view SHALL support opt-in serialized refresh of the protected snapshot and preserve independent source observations.

#### Scenario: Slow read and changed delay
- **WHEN** monitoring starts or resumes with a delay of 10, 30 or 60 seconds
- **THEN** read immediately if idle, prevent concurrent manual and timed reads and wait the selected delay after completion, resetting the wait on changes

#### Scenario: Interrupted monitoring
- **WHEN** the operator pauses, opens details or leaves Health
- **THEN** cancel scheduled and active automatic reads, ignore late results and retain the displayed snapshot while paused

#### Scenario: Independent recovery
- **WHEN** processing becomes historical, SQL becomes unavailable independently and both recover
- **THEN** show each snapshot's source times, historical warning and unavailable states independently and clear warnings on fresh observations

#### Scenario: Failed refresh
- **WHEN** a whole read fails during monitoring
- **THEN** show an unavailable snapshot and retry after the selected delay
