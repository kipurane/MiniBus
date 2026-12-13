## Purpose

Provide attributable results for each invocation of the shared verification command.

## ADDED Requirements

### Requirement: Independent run evidence
The shared command SHALL isolate requested evidence by run and preserve a consolidated full report with safe diagnostics.

#### Scenario: Reused output base
- **WHEN** a second run fails early with the same base
- **THEN** its report contains only current evidence and the first run remains available

#### Scenario: Full execution
- **WHEN** all stages finish
- **THEN** the summary retains stage durations, quick checks, observed test counts, exclusions, sanitized reasons and cleanup outcomes including both audits

#### Scenario: Failure or cancellation
- **WHEN** execution fails or receives a handled cancellation
- **THEN** the summary identifies the interrupted stage and unstarted stages, preserves available results and cleanup, and the original nonzero status reaches the caller
