## Why

Operators can mistake missing counts for an empty queue. Broker commands also bypass the public settings delegate, and some service failures and message identities lose useful context.

## What Changes

Route settings through the public entry point, preserve field presence, classify wrapped failures, resolve metadata fallbacks and await broker output.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` clarifies Service Bus diagnostic accuracy and output.

## Impact

The CLI and Azure Service Bus tooling provider change together. SQL commands, message delivery and broker permissions remain unchanged.
