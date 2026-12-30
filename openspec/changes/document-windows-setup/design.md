# Design

## Context

The Windows PR job runs quick checks. Interactive Aspire and isolated integration use different readiness checks.

## Goals / Non-Goals

Cover a fresh Windows checkout in PowerShell. Keep CI, emulator topology and shared services unchanged.

## Decisions

Use the same Podman fallback for all platforms in the shared Python runner. Its runtime controls preflight, Compose startup and teardown, and isolated Aspire. Interactive Windows AppHost startup supplies a process-local fallback before builder creation when ASPIRE_CONTAINER_RUNTIME is empty. Preserve explicit runtime selections and existing failure handling.

Keep installation and offline checks independent of container prerequisites. Point sample and site readers to one README procedure. Check Linux engine mode, service readiness, schema completion and shutdown explicitly.

## Risks / Trade-offs

Tool versions and PATH can drift. Include version probes and require separate Windows evidence because local parsing cannot confirm Windows installation or service startup.

## Shared Windows tests

The Podman CLI drives Compose. Shared SQL and storage fixtures also launch Testcontainers, so give the test process the [Podman machine pipe](https://podman-desktop.io/docs/migrating-from-docker/using-the-docker_host-environment-variable) as DOCKER_HOST. Fail before shared startup if the pipe setting is missing. Isolated tests use explicit service endpoints and need no machine pipe discovery.
