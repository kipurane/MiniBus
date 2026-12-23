# Proposal

## Why
Operators need to investigate growing histories without fetching a whole namespace or mistaking partial results for all matches.

## What Changes
- Measure SQL costs and page ordered lists with explicit truncation.
- Cap broker discovery and expose incomplete results.
- Let operators filter, save, share and safely export browser searches.

## Capabilities
### New Capabilities
None.

### Modified Capabilities
- `tooling-local-operations` gains bounded discovery and reusable searches.

## Impact
Tooling Core, SQL, Service Bus, CLI and Web. Preserve read-only access and existing array responses.
