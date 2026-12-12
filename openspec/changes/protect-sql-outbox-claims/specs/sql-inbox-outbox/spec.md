# Spec Delta

## ADDED Requirements

### Requirement: Only the current SQL outbox claim can change dispatch state
MiniBus SHALL give each claim a distinct token for its row and accept a success or failure only for the current outstanding claim. The store SHALL report whether the status update applied.

#### Scenario: Another worker reclaims a slow send
- **WHEN** a second worker reclaims an expired operation and the original worker reports success or transport failure
- **THEN** the store rejects the original result without changing the new claim, retry metadata or dispatch state
- **AND** the original dispatcher counts one failed operation and no success for that send
- **AND** a third worker cannot claim the operation within the new lease

#### Scenario: Decode failure after reclaim
- **WHEN** an earlier worker records a decode failure after a newer claim
- **THEN** the earlier failure cannot release, defer or quarantine the newer claim

#### Scenario: Current owner finishes
- **WHEN** the current owner reports success or failure even after lease expiry without a reclaim
- **THEN** the store accepts that result once and rejects any later result for that claim
- **AND** the outgoing identity remains stable across retries

#### Scenario: No outstanding claim
- **WHEN** an update targets an unclaimed, deferred, dispatched, quarantined or deleted row
- **THEN** the store reports rejection and preserves the existing state
