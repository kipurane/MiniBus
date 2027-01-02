## Purpose

Explore declared message paths without connecting to running infrastructure.

## ADDED Requirements

### Requirement: Directed declarations
The local map SHALL resolve outgoing routes against inputs with exact environment, message identity and destination.

#### Scenario: Event delivery
- **WHEN** a publication matches multiple subscriptions including the publisher's own
- **THEN** show all named subscriptions, mark self-subscription and distinguish conflicting declarations from confirmed traffic

#### Scenario: Scheduled event
- **WHEN** a schedule targets a topic
- **THEN** show matching subscriptions as scheduled paths

#### Scenario: Queue delivery
- **WHEN** commands or scheduled messages target queues
- **THEN** show the direction and operation and mark destinations lacking a matching queue consumer even when near matches exist

### Requirement: Accessible exploration
The catalog SHALL offer equivalent keyboard route navigation independent of activity and directory filters.

#### Scenario: Trace a connection
- **WHEN** a developer expands a context or ungrouped section, selects an endpoint and follows a neighbor in either layout
- **THEN** show incident routes for the new selection, preserve selection across layouts, and allow returning to all routes including unresolved ones

#### Scenario: Isolated endpoint
- **WHEN** a selected endpoint has no connections
- **THEN** retain its identity and explain the empty result
