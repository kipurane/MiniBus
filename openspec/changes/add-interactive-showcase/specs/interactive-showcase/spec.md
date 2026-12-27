## Purpose

Let a presenter demonstrate how MiniBus processes an order, isolates an Inventory failure and recovers the affected delivery while preserving completed work.

## ADDED Requirements

### Requirement: Isolated local presentation
The showcase SHALL provide a one-command local session with its own data and broker resources, explicit license acceptance and no Azure account dependency.

#### Scenario: Ready for a presentation
- **WHEN** a presenter follows the documented launch command with prerequisites satisfied
- **THEN** the launcher provides a loopback browser URL once the sample endpoints, storage, dispatcher, emulator messaging and management, inspection and recovery dependencies are ready
- **AND** the session starts with no orders and Inventory available

#### Scenario: Session ends or cannot start
- **WHEN** startup fails, times out, is interrupted or the presenter stops the session
- **THEN** the launcher reports failures without secrets and cleans up only owned processes and resources, reporting any incomplete cleanup
- **AND** existing local services remain available and a subsequent launch starts cleanly

### Requirement: Two views of one live order
The showcase SHALL update business outcomes automatically from observed processing and let viewers inspect the underlying evidence for the same order.

#### Scenario: Order succeeds
- **WHEN** the presenter places an order with Inventory available
- **THEN** the business view shows invoice creation, receipt command dispatch and a confirmed reservation for that order as they occur
- **AND** it makes no claim that the receipt reached a customer or payment completed

#### Scenario: Developer investigates an order
- **WHEN** the viewer expands technical details or reloads the selected order
- **THEN** the same order's history includes available message and correlation IDs, attempt outcomes, inbox and outbox evidence, payment saga state and access to read-only Tooling Web
- **AND** unavailable evidence is identified without exposing credentials, message bodies or full saga data

### Requirement: Reversible Inventory failure
The presenter SHALL be able to interrupt reservations in the current showcase without interrupting Billing.

#### Scenario: Second order encounters an outage
- **WHEN** the presenter enables the outage and places another order
- **THEN** Billing still creates the invoice and dispatches the receipt command while Inventory fails the initial attempt and three immediate retries without recording a reservation
- **AND** the view shows the failure reason and confirms dead-lettering only after observing the matching delivery in the Inventory dead-letter queue
- **AND** the first order remains unchanged

#### Scenario: Service restored
- **WHEN** the presenter restores Inventory
- **THEN** the failed order remains awaiting explicit recovery and no message is automatically resubmitted

### Requirement: Confirmed recovery of one reservation
The showcase SHALL restrict recovery to an authorized presenter confirming the selected order's current Inventory dead-letter queue head after restoration.

#### Scenario: Recover a failed order
- **WHEN** the presenter reviews the matching delivery, failure and destination, supplies a reason and confirms a fresh preview
- **THEN** the showcase audits recovery and resubmits only that command to Inventory with its original logical identity and a distinct transport ID
- **AND** it distinguishes a successful send from confirmed removal of the original dead letter and successful reservation
- **AND** it shows Recovered only after both removal and reservation are confirmed, with one reservation, unchanged invoice and receipt dispatch counts and the original failure still visible

#### Scenario: Unsafe recovery request
- **WHEN** the request lacks authorization, confirmation or a reason, Inventory is still down, the preview expired or the queue head differs from the selected delivery
- **THEN** the showcase explains the refusal without sending or settling a message

#### Scenario: Interrupted recovery
- **WHEN** send or settlement is uncertain or the presenter repeats a confirmation
- **THEN** the showcase preserves recovery evidence and prevents an automatic second send
- **AND** it identifies unresolved work for reconciliation without claiming success
