## Purpose

Keep a presenter’s order recoverable through interrupted submission within the same local session.

## ADDED Requirements

### Requirement: Durable showcase submission
The presenter host SHALL atomically persist each order and its Billing send and preserve the original identity through retries.

#### Scenario: Placement fails before commit
- **WHEN** order insertion fails after staging the command
- **THEN** neither the order nor a dispatchable command remains and placement can be retried

#### Scenario: Host restarts before send
- **WHEN** placement commits and the presenter host restarts before dispatch
- **THEN** the same order shows queued submission and a repeated stale placement is refused
- **AND** the existing dispatcher can deliver the committed command without another placement

#### Scenario: Acknowledgement is lost
- **WHEN** Billing receives a command but the producer lacks acknowledgement
- **THEN** the presenter can distinguish retry from confirmed dispatch and Billing processing
- **AND** replay preserves identity, produces one invoice and one reservation and allows the next order after completion

#### Scenario: Dispatch stops
- **WHEN** the producer row is quarantined or missing before Billing is observed
- **THEN** the presenter sees the unresolved state without a second placement or a claim of success

#### Scenario: Inventory broker unavailable during submission
- **WHEN** the Inventory dead-letter peek fails while SQL is available
- **THEN** the presenter retains submission evidence, sees queue availability is unknown and cannot act until a successful check

#### Scenario: Placement queued during refresh
- **WHEN** another presenter tab finishes an order while a placement click waits for polling
- **THEN** the delayed request retains the original order number and cannot create an additional order
