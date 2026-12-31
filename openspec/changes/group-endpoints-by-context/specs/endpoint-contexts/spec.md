## Purpose

Organize logical endpoints by business context independently of deployed workers.

## ADDED Requirements

### Requirement: Optional endpoint metadata
Tooling SHALL exchange optional context, owner, description and tags per exact environment and endpoint.

#### Scenario: Move between contexts
- **WHEN** an operator changes the context on an existing catalog entry
- **THEN** routes, persistence keys, replicas and conflicts remain unchanged and shared access stays denied before any catalog read

#### Scenario: Invalid annotations
- **WHEN** annotations contain unsafe labels, duplicate keys or unknown targets
- **THEN** export and load reject the catalog without echoing values

### Requirement: Local catalog views
Tooling Web SHALL offer a local context view and a flat view of the same declarations.

#### Scenario: Mixed catalog
- **WHEN** a local user switches views
- **THEN** both views show every logical endpoint with environment and available metadata, with a separate ungrouped section in context view for missing contexts including legacy catalogs

#### Scenario: Unavailable file
- **WHEN** reading fails
- **THEN** the browser distinguishes unavailable data from an empty catalog
