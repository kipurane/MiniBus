# Proposal

## Why

One operator role currently opens all provider data. Shared hosts need a trustworthy endpoint boundary.

## What Changes

Require endpoint-specific Entra roles, an environment label and an audit sink for shared reads. Offer managed identity configuration and a sanitized export. Preserve direct loopback development.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` adds shared read authorization and disclosure rules.

## Impact

Breaking for embedded web hosts using the generic operator role. No changes to CLI, storage or dispatch.
