## Purpose

Help developers choose a local verification mode while their sample services are running.

## ADDED Requirements

### Requirement: Independent readiness predictions
Preflight SHALL report shared integration, default Aspire launch, isolated integration and isolated Aspire verification independently in console and optional JSON evidence without starting services or tests.

#### Scenario: Developer stack running
- **WHEN** consumers occupy the shared broker's sample ports and isolated prerequisites are available
- **THEN** shared integration warns about competing consumers and both isolated modes report ready

#### Scenario: Missing prerequisites
- **WHEN** license acceptance, tools, runtime access, loopback ports or timeout settings are insufficient
- **THEN** each affected isolated mode identifies its own blockers without revealing probe output
- **AND** completed preflight exits zero and releases any temporary sockets
