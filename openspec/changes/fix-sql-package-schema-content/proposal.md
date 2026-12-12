# Proposal

## Why

Installing the SQL preview can make the C# compiler read schema scripts as source. Project references hide the problem, so a successful solution build alone cannot establish release readiness.

## What Changes

- Ship each schema script as NuGet content with build action `None`.
- Verify a clean Release package consumer with both .NET SDK 10 and 11 in local checks and CI.
- Retire the content exclusion workaround after verification.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `package-readiness` requires SQL scripts to remain available for deployment without affecting consumer compilation.

## Impact

Changes SQL package metadata, verification and documentation. Applications still deploy the same scripts in filename order. No runtime or schema changes.
