## ADDED Requirements

### Requirement: Shared web inspection

Shared Tooling Web SHALL require HTTPS, authenticated endpoint roles, an environment label and an audit record before disclosing operational data.

#### Scenario: Viewer reads one endpoint
- **WHEN** a scoped viewer lists or opens inbox or outbox metadata
- **THEN** the server constrains the query and response to the configured endpoint and strips headers and free-form errors

#### Scenario: Unproven scope
- **WHEN** a request lacks secure identity, requests another endpoint or targets aggregate health, saga or timeline data
- **THEN** the shared host denies access before reading

#### Scenario: Sensitive inspection
- **WHEN** an operator peeks an explicitly mapped destination or an administrator exports outbox metadata
- **THEN** lower roles are denied, audit failure prevents access and exports omit identifiers, headers, errors, bodies and state

#### Scenario: Host setup
- **WHEN** deploying with Entra and managed identities
- **THEN** the host can configure passwordless SQL and broker reads and show its environment and endpoint in the browser
