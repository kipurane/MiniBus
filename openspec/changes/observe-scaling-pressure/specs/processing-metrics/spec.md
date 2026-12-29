## ADDED Requirements

### Requirement: Downstream saturation monitoring
MiniBus SHALL provide a configurable endpoint saturation alert and a time-aligned view of dispatcher health, arrivals, settlements, host concurrency, SQL waits, throttling, lock loss and saga conflicts.

#### Scenario: Dependency outage
- **WHEN** arrivals persistently exceed successful settlements and the endpoint queue grows
- **THEN** the example alerts after a hold period even if the dispatcher is making progress

#### Scenario: Backpressure and recovery
- **WHEN** producers slow down, settlements overtake arrivals and queued work drains
- **THEN** the saturation alert clears and operators can verify the drain independently of alert state

#### Scenario: Incomplete observations
- **WHEN** a required queue or throughput input is absent or stale
- **THEN** the example warns about missing evidence and does not infer a healthy zero
