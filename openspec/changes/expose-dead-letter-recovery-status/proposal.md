## Why

After a restart the presenter must distinguish a broker acknowledgement from completed settlement. Reading private audit files in the showcase couples it to storage details and lets malformed evidence break order refresh.

## What Changes

Expose a route-authorized read-only status reader. Use it for showcase refresh and confirmation failures while preserving independent reservation checks.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` adds recovery status lookup.

## Impact

Tooling Core and Azure Service Bus packages, showcase host and smoke verification. Existing writers, journal format and broker behavior stay unchanged.
