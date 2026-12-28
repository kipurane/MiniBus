## ADDED Requirements

### Requirement: Read-only dead-letter recovery status
Tooling SHALL authorize each lookup for its configured route and return only durable recovery status without broker calls or journal changes.

#### Scenario: Restart during recovery
- **WHEN** an authorized host looks up a recovery ID after restart
- **THEN** it distinguishes missing, unavailable, uncertain send, acknowledged send, uncertain settlement and completed settlement

#### Scenario: Unsafe or unavailable evidence
- **WHEN** access is denied or the identifier is unsafe
- **THEN** lookup fails before file access
- **AND** locked, malformed or mismatched records never establish acknowledgement or completion

#### Scenario: Showcase refresh
- **WHEN** the presenter reloads a recovered order
- **THEN** the showcase uses tooling status and checks removal of the original delivery separately from a matching successful reservation
- **AND** uncertain evidence cannot enable a second send
