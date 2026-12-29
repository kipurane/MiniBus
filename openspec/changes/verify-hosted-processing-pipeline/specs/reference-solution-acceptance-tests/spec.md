# Spec Delta

## ADDED Requirements

### Requirement: Billing pipeline workloads
Reference acceptance SHALL exercise generated triggers, processor settlement, sample handling and timer dispatch together.

#### Scenario: Steady and burst
- **WHEN** 100 distinct invoices arrive paced at 20 ms or without pacing
- **THEN** each yields one completed command, one completed event, one receipt, one reservation and one persisted saga with a dispatched timeout
- **AND** the durable backlog drains

#### Scenario: Recovery
- **WHEN** the burst encounters a pre-send failure, lost acknowledgement and transient handler failure
- **THEN** retries recover and the extra delivery completes without repeating business effects
- **AND** pending work is observable before timer recovery and absent afterward

#### Scenario: Hosted comparison
- **WHEN** an approved isolated hosted run and baseline are available
- **THEN** report matched load, recovery, effect and drain evidence separately from emulator results
