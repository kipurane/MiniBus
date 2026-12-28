## Purpose

Compare bounded delivery workloads through an isolated Azure Functions consumer.

## ADDED Requirements

### Requirement: Hosted measurement
The benchmark SHALL require explicit opt-in, dedicated targets, bounded workload settings and a deadline.

#### Scenario: Unsafe invocation
- **WHEN** consent or required settings are absent or workload bounds are exceeded
- **THEN** the driver rejects the case before sending

#### Scenario: Completed case
- **WHEN** direct or outbox traffic runs under cold, steady, burst or injected sender failure conditions
- **THEN** the driver reports plan, observed instances, concurrency, payload, keys, latency percentiles, useful rate, drain time, SQL transaction and pool measurements and cost metadata after downstream settlement
- **AND** slow handlers, Blob round trips and outgoing batches can be exercised separately

#### Scenario: Inconsistent evidence
- **WHEN** a completion is missing, a logical effect repeats or the expected retry duplicate is absent
- **THEN** the command fails without a success row

#### Scenario: Hosted evidence
- **WHEN** operators publish Azure measurements
- **THEN** they record confirmed cold starts, configuration, profiles, cost and cleanup separately from local results
