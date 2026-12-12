# Spec Delta

## ADDED Requirements

### Requirement: Concurrent saga access
MiniBus SHALL support concurrent first use of a shared saga invoker and atomic creation and versioned writes within one in-memory store per data type and correlation ID.

#### Scenario: Concurrent first deliveries
- **WHEN** starting messages of the same type arrive together for distinct correlations on a fresh invoker
- **THEN** each handler can persist its own state without interference

#### Scenario: Overlapping starts for one key
- **WHEN** two attempts create the same missing saga in memory
- **THEN** exactly one creates version 1 and the other receives a SagaPersistenceException
- **AND** loading the saga returns the winner's isolated snapshot

#### Scenario: Competing saves and completions
- **WHEN** two saves or a save and completion compete using the same loaded version
- **THEN** only one advances the version and the other receives a stale SagaPersistenceException
- **AND** a retry can reload the winning state and version, with completed sagas remaining terminal

#### Scenario: Conflict already exists before the write
- **WHEN** a caller attempts a duplicate create or supplies an already stale version
- **THEN** the store reports a SagaPersistenceException before cloning the supplied state
