# Design

## Context

The Python runner already allocates ports, checks service readiness, requires TRX cases and scopes down to a unique project.

## Goals / Non-Goals

Verify Docker Desktop isolation on demand. Leave ordinary integration, CI and provisioning unchanged.

## Decisions

Require explicit isolated mode. Check Docker engine metadata and capture shared IDs and start times with readiness checks. Query Docker by Compose project label after down so stopped containers count too. Use the existing cleanup report and exception precedence. Record actual Windows execution separately since engine metadata alone cannot establish the client OS.

## Risks / Trade-offs

Concurrent shared restarts invalidate the run even when unrelated. Require a stable shared stack. Never remove leftovers automatically beyond existing Compose teardown.
