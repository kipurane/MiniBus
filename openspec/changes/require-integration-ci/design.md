# Design

## Context

The local runner uses Podman and validates named tests from fresh TRX reports. Hosted Linux runners provide Docker Compose.

## Goals / Non-Goals

Reuse the suite list, readiness checks and skip detection. Keep live credentials out of automatic jobs. Preserve local Podman defaults.

## Decisions

Use Docker on hosted Ubuntu and the existing Billing Compose file. Read license acceptance from a repository variable, fail closed when absent and use a stable check name for pull requests and merge queues. Exercise startup and report rejection offline as well as running the local suites.

## Risks / Trade-offs

Docker timestamps differ from Podman. Check logs only from the current start. A required workflow needs a successful hosted run before rollout to avoid blocking merges.
