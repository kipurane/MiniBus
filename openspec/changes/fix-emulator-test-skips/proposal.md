# Proposal

## Why

The [architecture review](../../../docs/architecture-review.md#verification-scope) found that xUnit counts unavailable emulator workflows as failures. Developers have to exclude the fixture, which also hides whether broker coverage ran.

## What Changes

- Report each unavailable emulator scenario as a named skip with a reason during ordinary test runs.
- Exercise the installed test adapter offline and verify the required integration command rejects those same results.
- Replace the exclusion workaround with guidance for ordinary and required runs.

## Capabilities

### Modified Capabilities

- `reference-solution-acceptance-tests` extends the local skip guarantee to all emulator scenarios and specifies when the integration command must fail.

## Impact

The acceptance test project, verification checks and local testing documentation change. Framework packages, live Azure opt-in and repository branch settings stay unchanged.
