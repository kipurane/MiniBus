## ADDED Requirements

### Requirement: Shared catalog scope
Tooling Web SHALL allow opt-in shared topology reads only for the host environment and individually granted endpoints.

#### Scenario: Authorized directory
- **WHEN** a host viewer opens the configured shared catalog
- **THEN** audit each authorized endpoint before any file read and show only granted endpoints and connections between them

#### Scenario: Failed prerequisite
- **WHEN** audit fails or a selected export contains another endpoint or environment
- **THEN** return no graph and perform no file reads on audit failure

#### Scenario: Hidden endpoint
- **WHEN** an endpoint lacks an exact role or configured source
- **THEN** exclude it from edges, totals and searches, treat its bookmark like an unknown endpoint and deny out-of-scope exports and direct record requests before provider access

#### Scenario: Existing deployments
- **WHEN** the shared host has no catalog sources
- **THEN** retain single-endpoint restrictions including catalog denial

#### Scenario: Opted-in shared bookmark
This scenario supersedes the shared case in the pending endpoint-pages “Unknown or shared link” scenario only for opted-in sessions.
- **WHEN** a shared viewer opens an authorized environment and endpoint pair
- **THEN** show only its projected connections, without local catalog details, activity or record shortcuts

#### Scenario: Unproven connection
- **WHEN** declarations conflict or the contract, destination or entity kind cannot be matched exactly
- **THEN** omit that connection and suppress ambiguous schedules
