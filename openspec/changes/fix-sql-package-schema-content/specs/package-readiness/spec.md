# Spec Delta

## ADDED Requirements

### Requirement: SQL schema scripts are non-compiling package content
The Release package for `MiniBus.Persistence.Sql` SHALL deliver every SQL schema script exactly once under `contentFiles/any/any/Schema/` with its original filename and contents and a restored build action of `None`.

#### Scenario: An application obtains deployment scripts
- **WHEN** a developer installs the SQL package
- **THEN** the packaged scripts match the complete source schema set and retain their filename ordering for application-managed deployment

#### Scenario: Clean consumer builds with either supported SDK
- **WHEN** an empty `net10.0` C# project references only the Release SQL package with default assets and restores into a fresh package cache using .NET SDK 10 or 11
- **THEN** every schema script has build action `None` in the restored assets
- **AND** the project builds without excluding content or compiling SQL as C#
