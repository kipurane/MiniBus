## ADDED Requirements

### Requirement: Release artifacts are exercised in CI
MiniBus SHALL time clean and incremental Release solution packs and verify their outputs in pull request checks.

#### Scenario: Matching release toolchains
- **WHEN** a developer or CI runs the release check
- **THEN** it uses .NET SDK 10 and Node 24 or stops before packing with a diagnostic

#### Scenario: Consumers use the packaged release
- **WHEN** the solution is packed from clean sources
- **THEN** the installed CLI displays help and the installed template generates a Function App that builds against the local packages

#### Scenario: Assets change between builds
- **WHEN** the client changes and the solution is packed again
- **THEN** CI reports both durations and rejects missing, stale or extra packaged web assets on either run

### Requirement: Web dependencies follow the lockfile
Default web pack and publish SHALL use locked dependencies and build the client before collecting its output.

#### Scenario: Existing dependency tree
- **WHEN** the lockfile changes with node_modules present
- **THEN** the next build replaces stale dependencies and includes the new client output

#### Scenario: Invalid dependency inputs
- **WHEN** the manifest disagrees with the lockfile
- **THEN** client installation fails without rewriting the lockfile
