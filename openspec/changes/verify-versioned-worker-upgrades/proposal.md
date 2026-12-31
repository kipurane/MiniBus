## Why

The rolling rehearsal compiles both revisions into the test assembly. It cannot catch a release that changes the SQL saga key by moving or versioning the data type.

## What Changes

Build two worker assemblies with distinct versions, exercise their registrations against the same SQL and broker state, and check compatibility against the deployed saga key offline.

## Capabilities

### Modified Capabilities

- `reference-solution-acceptance-tests` adds assembly compatibility coverage for rolling upgrades.

## Impact

Acceptance fixtures, deployment guidance and local verification only. Production serialization and SQL schema stay unchanged.
