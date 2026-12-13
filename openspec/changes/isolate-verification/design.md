## Context

The emulator workflow hardcodes Billing SQL separately from persistence test settings. Compose also pins names independently of project selection.

## Goals / Non-Goals

Isolate verification without changing shared defaults. Automated Aspire workflow verification is a separate backlog item.

## Decisions

Use a random Compose project, scoped names and loopback ports. Reuse Billing topology and inspect actual mappings and current startup logs before passing local settings to test processes. Use project-scoped teardown in a finally block. Keep Aspire overrides in sample configuration.

## Risks / Trade-offs

A concurrent bind can race port selection. Fail startup instead of falling back to shared services. Forced process kills cannot run cleanup.
