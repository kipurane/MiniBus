# Proposal

## Why

A handler can accidentally send distinct messages with the same inbox identity or a reference to its parent's Blob. This can suppress valid work, deliver the wrong body and disclose retry diagnostics to unrelated consumers.

## What Changes

- Separate fresh sends, publications and schedules from delayed retry copies at the handler context.
- Preserve correlation, causation and application headers while isolating message IDs, type, content, retry, exception and claim-check metadata.
- Verify direct delivery and SQL outbox replay after a claim-checked retry, including a scheduled timeout.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `azure-functions-adapter` defines which received headers can flow into a new operation through `MiniBusContext`.

## Impact

Affects handlers and sagas using the Functions adapter. The change leaves explicit transport headers, stored outbox rows, retry routing and public APIs intact.
