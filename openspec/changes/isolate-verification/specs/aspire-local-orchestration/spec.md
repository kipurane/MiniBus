## ADDED Requirements

### Requirement: Configurable local endpoints
The AppHost SHALL support alternative infrastructure and Functions ports.

#### Scenario: Local overrides
- **WHEN** alternate host ports are configured
- **THEN** published ports, Functions arguments and local client connections agree

#### Scenario: Default launch
- **WHEN** no overrides are supplied
- **THEN** the existing ports and shared parameters remain in effect
