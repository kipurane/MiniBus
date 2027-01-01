# Design

## Context

Doctor already compares retention with replaySeconds and reads each queue and subscription topic. Neither SQL schema presence nor a successful metadata probe establishes protection.

## Goals / Non-Goals

Identify gaps without management writes, additional network calls or claims about business idempotency. Actual host settings remain operator supplied.

## Decisions

Use optional inboxEnabled keyed by exact endpoint name so a mixed deployment can report partial evidence. Reuse replaySeconds for the entire worst-case elapsed interval, independent of SQL dispatcher backoff. Preserve short retention as a failure. Treat omitted durations as unknown, including dependent payload coverage. Keep the existing resource check and derive a separate detection row from the same read. Use warning for known disabled protection and unavailable for unknowns.

## Risks / Trade-offs

Older automation may see exit 2. Refresh manifests with effective settings and handle warnings before rollout. Remove inboxEnabled before using an older strict reader. Reports use array positions to avoid echoing user input.
