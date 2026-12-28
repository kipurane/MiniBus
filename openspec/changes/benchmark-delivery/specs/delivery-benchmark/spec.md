## Purpose

Compare two delivery paths under repeatable local contention and dependency faults.

## ADDED Requirements

### Requirement: Local delivery baseline
The benchmark SHALL compare direct sends and SQL outbox replay through an isolated emulator to committed SQL saga effects and settlement.

#### Scenario: Load matrix
- **WHEN** a developer runs the benchmark
- **THEN** steady, burst and transient failure workloads cover both paths at low and higher concurrency with unique and shared saga keys
- **AND** each reports p50/p95/p99 latency, throughput, allocations, pool waits, lock losses, backlog recovery and duplicate effects

#### Scenario: Ambiguous send
- **WHEN** an accepted send loses acknowledgement
- **THEN** retry preserves logical identity and the run verifies persisted effects and settled deliveries before reporting success

#### Scenario: Late replay
- **WHEN** another send succeeds after the expected deliveries settle
- **THEN** the benchmark detects the mismatch after dispatch finishes and fails the case

#### Scenario: Incomplete run
- **WHEN** a workload fails or times out
- **THEN** the command fails and the runner tears down its disposable stack
