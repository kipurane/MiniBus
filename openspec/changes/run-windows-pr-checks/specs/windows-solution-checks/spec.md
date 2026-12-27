## Purpose

Give contributors a Windows build and offline test result for each pull request.

## ADDED Requirements

### Requirement: Windows solution verification
The pull request workflow SHALL run an independent windows-latest job that restores and builds MiniBus.sln and runs the shared offline .NET selection without service credentials or containers.

#### Scenario: Clean pull request
- **WHEN** a pull request triggers verification
- **THEN** Windows runs restore, build and serial filtered tests with live Azure disabled and Ubuntu retains its runner checks

#### Scenario: Invalid selection or failed step
- **WHEN** restore, build, selection or testing fails or the filter is empty
- **THEN** verification fails immediately without falling back to an unfiltered run
