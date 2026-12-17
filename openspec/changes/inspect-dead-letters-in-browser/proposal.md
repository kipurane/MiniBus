# Inspect dead letters alongside a SQL timeline

## Why

When Billing dispatches a reservation but Inventory shows no result, a developer has to leave the [local timeline](../../../samples/MiniBus.Samples.AppHost/README.md) and manually compare IDs with [CLI output](../add-service-bus-inspection/proposal.md). The existing dead-letter reader can supply the same metadata alongside the active correlation without scanning the namespace.

## What Changes

- Offer an opt-in, read-only peek at one queue or subscription dead-letter queue (DLQ) in local Tooling Web. Highlight exact correlation matches in the returned sample.
- Keep the SQL timeline independent. Explain the sample limit and distinguish a missing match from an unavailable broker.
- Schedule this after the [CLI diagnostics and stale browser response fixes](../../backlog.md#tooling-and-local-operations).

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` adds a bounded web peek over the existing broker reader.

## Impact

Tooling Web API, client, package dependencies, tests and local documentation. Namespace inventory, remote hosting, message bodies, retry, resubmission and replay stay out of scope.

## Follow-ups from PR #15

Cancel obsolete browser reads and automate the package smoke test with real dead letters in an owned emulator queue. Keep broker writes confined to the test fixture.
