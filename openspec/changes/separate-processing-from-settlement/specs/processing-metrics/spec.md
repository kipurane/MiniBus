## ADDED Requirements

### Requirement: Audit and settlement have independent results
MiniBus SHALL count audit writes, completions and dead-letter operations separately by bounded operation and result. Each non-cancelled attempt SHALL report one terminal outcome after the required operations finish.

#### Scenario: Completion timeout or lock loss follows audit
- **WHEN** audit succeeds and completion times out or loses the lock
- **THEN** metrics distinguish the successful audit and failed completion, with one failed attempt and no completed attempt

#### Scenario: Audit fails before completion
- **WHEN** an audit write fails
- **THEN** MiniBus reports one failed audit and one failed attempt with no settlement measurement

#### Scenario: Successful completion without audit
- **WHEN** settlement succeeds with audit disabled
- **THEN** MiniBus counts the successful settlement and the terminal attempt without recording an audit operation

#### Scenario: Caller owns settlement
- **WHEN** the caller supplies no message actions
- **THEN** MiniBus reports configured audit results and records no settlement operation
