# Proposal

## Why

Source builds can pass while a packaged tool fails to install or a web package ships yesterday's client. Existing web builds also reuse dependencies after lockfile edits.

## What Changes

- Exercise a clean Release solution pack and an incremental repeat in CI and report elapsed times.
- Install the CLI and template from those packages, compile the generated app and compare packaged assets to Vite output.
- Use locked npm installs for web pack and publish and invalidate stale dependencies.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `package-readiness` gains consumer and frontend freshness checks.

## Impact

Affects the verification workflow, local scripts and web build targets. No package publication or runtime configuration changes.
