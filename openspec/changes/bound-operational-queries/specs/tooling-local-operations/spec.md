## ADDED Requirements

### Requirement: Bounded operational discovery
Tooling SHALL cap SQL lists and broker discovery and identify partial results.

#### Scenario: History has tied timestamps
- **WHEN** a caller follows a SQL list cursor under the same filters
- **THEN** unchanged records appear once in deterministic order and only a page with further matches offers a cursor

#### Scenario: Invalid continuation
- **WHEN** a malformed cursor is supplied
- **THEN** the request fails without executing an unbounded query

#### Scenario: Inventory exceeds budget
- **WHEN** broker enumeration reaches the entity or page budget with more results
- **THEN** discovery stops and reports truncation, including in aggregate health

#### Scenario: Timeline exceeds the limit
- **WHEN** matching fragments exceed the requested limit
- **THEN** the timeline identifies the partial history

### Requirement: Reusable browser searches
Tooling Web SHALL support view-appropriate endpoint, message ID, message type, status and time filters, message timeline lookup and reusable searches.

#### Scenario: Restore a search
- **WHEN** an operator saves a search or shares its link
- **THEN** opening it reapplies supported filters within the current session permissions

#### Scenario: Export a search
- **WHEN** an authorized operator exports filtered records
- **THEN** a bounded JSON export contains allowlisted operational metadata and excludes identifiers, payloads, headers and errors
