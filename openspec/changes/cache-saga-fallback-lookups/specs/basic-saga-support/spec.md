## ADDED Requirements

### Requirement: Bounded saga fallback lookup reuse

A nonempty SagaRegistry SHALL reuse immutable fallback results by message type within a single registration snapshot and retain at most 64 fallback keys per snapshot.

#### Scenario: Repeated derived messages and misses
- **WHEN** a caller repeats a non-exact lookup before eviction or registration
- **THEN** the registry reuses the distinct assignable definitions in their original order or the empty result

#### Scenario: Concurrent registration
- **WHEN** registration overlaps lookup
- **THEN** each lookup sees a complete snapshot and subsequent lookups after publication include new mappings
- **AND** an exact mapping takes precedence over all assignable mappings

#### Scenario: Capacity reached
- **WHEN** callers request more than 64 different fallback types
- **THEN** the registry evicts cached results and recomputes correct matches on demand
