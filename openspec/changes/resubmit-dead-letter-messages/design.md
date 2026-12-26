## Context

Service Bus can peek by sequence but normally locks only the next available message. Sending and settling can fail independently.

## Goals / Non-Goals

Support one non-session delivery per explicit action. Exclude bulk replay, topic publishing, automatic retries and new CLI or web controls.

## Decisions

Bind the host's authenticated principal and fixed route at construction. Check permission for preview and execution. Compare a short-lived preview against one locked delivery. Construct both clients from one namespace configuration and disable SDK messaging retries. Verify a queue destination without active or dead-letter forwarding through management before sending. Preserve the processor's original inbox key with a distinct deterministic transport ID. A local exclusive file per source delivery records intent before sending and acknowledgement before completion. A repeat after acknowledged send can only settle.

## Risks / Trade-offs

Use a single trusted recovery installation and persistent disk. An interrupted or uncertain send requires manual reconciliation. Never infer rejection from a timeout. Operators own endpoint isolation, queue topology and business idempotency.
