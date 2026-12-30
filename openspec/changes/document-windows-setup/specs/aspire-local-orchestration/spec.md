## ADDED Requirements

### Requirement: Windows local container runtime
Windows verification and the interactive sample AppHost SHALL default to Podman when their runtime setting is absent or empty and respect explicit Docker selection.

#### Scenario: Default verification
- **WHEN** MINIBUS_CONTAINER_RUNTIME is unset or empty
- **THEN** preflight, integration startup and cleanup, and isolated Aspire select Podman

#### Scenario: Docker override
- **WHEN** MINIBUS_CONTAINER_RUNTIME is docker
- **THEN** verification uses Docker including the Docker Desktop check

#### Scenario: Podman unavailable
- **WHEN** default verification cannot reach Podman
- **THEN** container readiness is blocked without switching to Docker

#### Scenario: Direct Windows AppHost launch
- **WHEN** the developer starts the AppHost directly on Windows
- **THEN** it defaults to Podman and retains an explicit ASPIRE_CONTAINER_RUNTIME selection

#### Scenario: Shared Windows Testcontainers
- **WHEN** shared integration selects Podman on Windows
- **THEN** Testcontainers uses the local Podman machine pipe even if DOCKER_HOST points elsewhere
- **AND** a missing pipe setting blocks shared tests without blocking isolated verification
