## ADDED Requirements

### Requirement: Read-only deployment doctor

The CLI SHALL report read-only deployment checks in table and JSON formats without disclosing credentials, provider errors or payloads.

#### Scenario: SQL deployment drift
- **WHEN** required columns or enabled index keys are missing or undispatched work lacks a declared endpoint
- **THEN** doctor identifies the affected check without changing stored work

#### Scenario: Broker and storage inspection
- **WHEN** queues, topics, subscriptions, SQL filter sets or claim-check container access differ from the deployment description
- **THEN** doctor reports affected resources using metadata reads only

#### Scenario: Host configuration and telemetry
- **WHEN** dispatcher ownership is incomplete, retry settings are invalid, retention cannot cover replay or scheduled retries, or processing observations are stale or incomplete
- **THEN** doctor reports the corresponding failed checks

#### Scenario: Partial evidence
- **WHEN** a provider denies access or a setting is absent
- **THEN** doctor distinguishes blocked and unavailable checks from failures, continues independent checks and returns nonzero for an incomplete report
