# Design

## Context

The sample starts Function hosts that compete with acceptance tests. The test runner can also succeed with skipped or missing tests.

## Goals / Non-Goals

Run just the local integration suites. Keep normal test discovery and live broker opt-in unchanged.

## Decisions

Start only Compose services. Check the current emulator startup, ports and Podman API with bounded readiness polling. Inspect fresh TRX output per project to enforce coverage independently of console text.

## Risks / Trade-offs

Keep the stack running for reuse. Require explicit license acceptance before startup and document how to stop it.
