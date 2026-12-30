## Purpose
Give local sample operators a repeatable way to observe processing outcomes through existing tooling.

## ADDED Requirements

### Requirement: Sample worker processing observations
Billing and Inventory SHALL optionally export atomic processing health files using structured outcomes since worker startup.

#### Scenario: Disabled
- **WHEN** no export directory is configured
- **THEN** neither worker installs the exporter

#### Scenario: Measured outcomes
- **WHEN** workers start and then observe immediate retries, scheduled retries, propagated failures or dead letters
- **THEN** start at measured zero and count each retry or failure outcome once with a safe representative message ID

#### Scenario: Partial evidence
- **WHEN** an endpoint is missing or a positive count lacks a safe example
- **THEN** keep uncovered counts unknown and preserve independent measurements

#### Scenario: Interrupted publication and recovery
- **WHEN** writes fail or a worker stops and later resumes
- **THEN** preserve complete snapshots, let old evidence go stale and expose refreshed observations through doctor, health JSON and dashboard health
