# Design

## Context

The Aspire reference workflow already runs Billing, its SQL dispatcher, Inventory, Tooling Web and the backing services. The verifier seeds one invoice, queries SQL through tooling and watches Inventory logs. Inventory currently keeps reservations in memory. Billing emits InvoiceCreated and dispatches a receipt command. The sample has no customer delivery confirmation.

The unarchived `resubmit-dead-letter-messages` change supplies the authorized recovery action and journal. Its emulator experiment used an internal constructor. The showcase depends on that change and must exercise the public provider path.

## Goals / Non-Goals

Keep both audiences on the same live order. Let the presenter pause indefinitely at the failure. Keep demo controls out of normal sample launches and packaged inspection tools.

Exclude live Azure, arbitrary destinations, bulk replay, payload editing, payment completion and additional fault scenarios.

## Decisions

### Launch a separate sample host

Use `ACCEPT_EULA=Y ./eng/showcase.sh` after prerequisite setup and explicit acceptance. Reuse the isolated Aspire verifier's free ports, temporary settings, session containers and ownership tracking. A dedicated launch mode keeps resources running until shutdown instead of seeding and exiting. Bound readiness checks for schema, Functions, dispatcher, SQL reads, emulator topology, DLQ peek and recovery journal access. Refuse external connection overrides. Never tear down the shared stack.

Serve a small same-origin page and API from a loopback-only sample host. A one-time local bootstrap establishes a presenter session. Validate host, origin, session and anti-forgery tokens for writes. Keep secrets out of URLs and logs. A separate host preserves Tooling Web's read-only credentials and API. Link to it with a copyable correlation ID.

### Build one history from real outcomes

Reuse Billing's seed message construction with a fresh invoice and message ID per order. Store the association before sending. Poll a bounded order snapshot so a refresh can rebuild the view without a live event stream. Follow the Billing inbox and outgoing operation IDs, then the invoice saga key. Count committed InvoiceCreated operations and dispatched receipt commands per order. Label dispatch accurately. Show unavailable or stale sources explicitly.

Use session SQL tables for the outage flag, attempt history, observed dead-letter metadata and reservations. Add these only during showcase schema setup. A showcase Inventory dependency checks the flag before writing a reservation. Record failed attempts independently of rolled-back work, then throw through the ordinary retry policy. Keep the existing three immediate retries. Enforce a unique reservation per invoice for this single-item example. This provides durable evidence across refreshes and avoids inferring success from console output.

### Recover one queue delivery

Keep one unresolved order at a time to match queue-head recovery. Persist the observed sequence, enqueue time and identity before recovery. Match the broker peek to the order's outgoing Inventory command, then bind the provider preview to that same delivery and presenter on the server. Reject mismatches and recheck restoration on confirmation. Serialize outage changes and recovery. Never derive a destination from browser input.

Add a supported emulator configuration to the recovery provider that binds both ports to the same loopback emulator. Retain queue safety checks, disabled SDK retries and the fixed inventory-queue route. Reuse the authorized action and its durable journal. Keep the journal across host restarts and preserve unresolved evidence on shutdown. Surface uncertain outcomes for reconciliation. Never retry a send from a polling request.

Show dispatch acknowledgement, settlement and the observed reservation separately. Compare the original Billing counts before and after recovery. Keep the failed attempts visible even after settlement removes the broker record.

## Risks / Trade-offs

- Immediate retries can finish between screen updates. Persist each attempt and display the history without adding artificial delays.
- A missing broker result could reflect a read failure. Require positive settlement evidence and reservation data before reporting recovery.
- Session startup can exceed the talk time. Document a warm-up check, an actionable timeout and a clean relaunch procedure.

## Migration Plan

Ship the opt-in launcher and sample with the emulator provider addition. Existing databases require no migration. Stop the session and use the standard AppHost to return to the existing workflow.
