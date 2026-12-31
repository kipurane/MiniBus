# Synthetic workloads

## Purpose

Give developers reproducible local data for operational inspection and repeatable traffic for checking delivery correctness and performance.

## ADDED Requirements

### Requirement: Reproducible profiles

The runner SHALL describe the effective profile, seed, time origin, logical input count or duration, and expected outcomes before executing synthetic work.

#### Scenario: Repeat a plan
- **WHEN** a developer repeats a profile with the same generator version, seed, time origin and options
- **THEN** the planned identities, correlations, relative arrival times, payloads and expected effects match across runs

#### Scenario: Small defaults
- **WHEN** the developer selects smoke or demo without a count
- **THEN** smoke plans 20 logical inputs including duplicate delivery and retry cases, and demo plans 1,000 inputs with linked Billing and Inventory histories

#### Scenario: Invalid settings
- **WHEN** the profile is unknown, a limit is nonpositive or options conflict
- **THEN** the runner explains the invalid setting and exits unsuccessfully before allocating infrastructure

### Requirement: Run isolation

The runner SHALL use synthetic data and disposable local resources exclusively, keep credentials out of output and report cleanup failures.

#### Scenario: Existing services
- **WHEN** shared services are active and external connections are configured
- **THEN** workload writers, consumers and probes use only the owned stack and existing services remain available and unchanged

#### Scenario: Exit and cleanup
- **WHEN** a run finishes, fails, times out or receives cancellation
- **THEN** it stops owned processes, attempts removal of owned containers and volumes, and identifies any leftovers with a failing exit status

### Requirement: Historical inspection

Historical mode SHALL populate linked SQL records across a configurable time window without publishing messages or dispatching staged work.

#### Scenario: Inspect realistic history
- **WHEN** a developer opens the default realistic dataset of 50,000 logical inputs
- **THEN** Tooling filters, pages and correlation timelines agree with the expected inbox, pending, failed and dispatched outbox records and retained saga state
- **AND** query measurements are labeled as historical reads and exclude delivery throughput

### Requirement: Live delivery correctness

Live mode SHALL send through the local MiniBus pipeline and verify expected outcomes per logical input against observed durable effects within a bounded drain period.

#### Scenario: Controlled traffic
- **WHEN** a developer runs performance with a selected rate, concurrency, payload distribution and steady or burst traffic
- **THEN** the run offers 100,000 logical inputs by default and reports actual arrivals, retries, duplicate suppression, dead letters, recoveries and settlements separately

#### Scenario: Incorrect effects
- **WHEN** a required reservation is absent after drain or one invoice produces two reservations
- **THEN** the run fails and identifies affected logical inputs even if aggregate counts match

### Requirement: Comparable results

The runner SHALL provide a machine-readable report with effective settings, environment, revision, correctness and cleanup outcomes and distinguish unavailable measurements from zero.

#### Scenario: Compare equivalent runs
- **WHEN** two successful runs share workload, measurement definitions and environment apart from the revision under test
- **THEN** the comparison shows changes in applicable throughput, p50/p95/p99 latency, backlog, drain time, SQL and Tooling API timings, memory and allocations

#### Scenario: Unsuitable baseline
- **WHEN** either run is incomplete, failed or uses incompatible settings or measurement conditions
- **THEN** the comparison explains why it cannot produce a valid performance delta

### Requirement: Bounded stress and soak

The runner SHALL support opt-in stress and soak profiles with finite limits, periodic observations and controlled disruption followed by recovery.

#### Scenario: Saturation and recovery
- **WHEN** stress offers its default one million inputs with a temporary consumer pause
- **THEN** the report shows backlog growth, peak depth, drain time after resumption and any unreconciled inputs at the deadline

#### Scenario: Sustained operation
- **WHEN** soak reaches its configured duration
- **THEN** arrivals stop, drain and reconciliation run, and time series show memory, throughput, latency and backlog throughout the run
