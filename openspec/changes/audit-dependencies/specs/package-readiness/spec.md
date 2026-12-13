## ADDED Requirements

### Requirement: Dependency audits enforce a severity threshold
MiniBus SHALL audit direct and transitive solution NuGet and tooling client npm dependencies on pull requests and a schedule, including platform-specific Aspire Dashboard packages.

#### Scenario: Platform coverage
- **WHEN** CI audits the solution
- **THEN** Linux x64 and macOS ARM64 restores each verify the matching Dashboard package

#### Scenario: Findings are actionable
- **WHEN** an audit finds affected packages
- **THEN** it reports package names, resolved versions, severity and advisory links
- **AND** high or critical findings fail the check while lower severity findings alone pass

#### Scenario: Incomplete checks
- **WHEN** advisory retrieval fails or an expected Dashboard is absent
- **THEN** the affected check fails
