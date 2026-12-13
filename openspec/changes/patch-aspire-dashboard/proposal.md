# Proposal

## Why

NuGet reports [GHSA-4g86-54fm-h9h8](https://github.com/advisories/GHSA-4g86-54fm-h9h8) for the sample's transitive macOS ARM64 Dashboard SDK 13.4.4.

## What Changes

- Upgrade the AppHost SDK and hosting package together and guard against version drift.
- Check NuGet resolution and smoke-test local orchestration.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

None. The sample dependency update preserves the existing Aspire orchestration contract.

## Impact

Only the sample AppHost and its verification depend on this version choice. Runtime packages and manual startup stay unchanged.
