# Design

## Context

The local host serializes actions and checks the latest order number. Its lifetime can be shorter than the isolated SQL and emulator session.

## Goals / Non-Goals

Recover within that session. Preserve Inventory recovery authorization and the disposable launcher's cleanup boundary.

## Decisions

Use SqlMiniBusOutboxWriter with sample identities and a Showcase endpoint. The unfiltered Billing dispatcher already routes CreateInvoice. Capture its generated ID on the order in the same transaction. Lock the latest number during placement to reject stale requests even across hosts or an uncertain commit. A direct resend would require separate durable state and retry ownership.

Read the producer row separately from Billing outputs because its source marker equals the invoice command ID. Surface retry and quarantine independently of inbox evidence. Keep quarantine under the existing operator procedure. Bound the queue peek to five seconds so a broker failure leaves SQL evidence visible. Block actions when the head is unknown. A click waiting for a poll retains the number displayed when the presenter clicked.

## Risks / Trade-offs

Timer polling adds latency. Duplicate delivery depends on retained Billing inbox evidence. A new launcher session deletes that evidence. Never recreate the order to resolve an uncertain send.
