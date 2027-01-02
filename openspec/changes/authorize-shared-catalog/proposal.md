# Proposal

## Why
UI-06 needs a shared directory and map without disclosing unrelated deployments or topology.

## What Changes
- Opt into additional endpoint declarations through individual role checks and audit.
- Limit the shared map and endpoint pages to authorized connections. Preserve the existing operational scope.

## Capabilities

### New Capabilities
None.

### Modified Capabilities
- `tooling-local-operations` adds a restricted shared catalog to Tooling Web.

## Impact
Tooling Web host configuration, session and catalog API, React navigation and deployment guidance.
