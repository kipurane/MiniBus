## Why

Linux-only builds can miss platform-specific advisories such as the earlier macOS ARM64 Dashboard finding. New advisories can also appear between pull requests.

## What Changes

- Audit the solution and tooling lockfile on pull requests and a weekly schedule.
- Show affected versions and links, block high and critical issues and reject incomplete checks.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `package-readiness` gains a reproducible dependency audit policy.

## Impact

Affects CI, local verification and documentation. Refresh affected locked client dependencies where compatible.
