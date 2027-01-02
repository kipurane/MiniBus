## Purpose

Inspect a declared endpoint in one environment and reach its read-only operational records safely.

## ADDED Requirements

### Requirement: Local endpoint inspection
The directory and map SHALL link to a reloadable page keyed by exact environment and endpoint.

#### Scenario: Follow a dependency
- **WHEN** a local operator opens a page
- **THEN** show incoming and outgoing dependencies, handlers, inputs, session settings, persistence, dispatcher and matching activity with source, interval and coverage

#### Scenario: Missing evidence
- **WHEN** activity is unavailable or declarations conflict
- **THEN** keep declarations visible and identify missing activity or conflicting variants

#### Scenario: Unknown or shared link
- **WHEN** a pair is absent or access is shared
- **THEN** show no endpoint details and never fetch shared catalog data

### Requirement: Owned records
The page SHALL limit shortcuts to unambiguous declarations and configured providers in the matching environment.

#### Scenario: Durable worker
- **WHEN** a worker uses inbox and outbox persistence
- **THEN** link to exact endpoint searches and offer active sagas only for the explicitly declared sole saga owner

#### Scenario: Direct consumer and producer
- **WHEN** a direct consumer owns a unique queue or subscription
- **THEN** offer a prefilled dead-letter peek without SQL links and omit that peek for competing consumers and send-only producers

#### Scenario: Missing ownership
- **WHEN** providers lack a binding, environment differs or replicas disagree
- **THEN** suppress affected shortcuts
