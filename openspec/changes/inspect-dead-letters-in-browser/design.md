# Design

## Context

The [CLI inspection change](../add-service-bus-inspection/specs/tooling-local-operations/spec.md) defines the destination, limits and metadata allowlist. SQL timelines represent persisted history. A peek is a point-in-time sample.

## Goals / Non-Goals

Support local diagnosis from a known destination. Keep broker reads explicit and independent of SQL queries. Exclude automatic discovery, background polling and historical broker events.

## Decisions

- Register the existing `IMiniBusDeadLetterReader` independently of the SQL setup. Use server-side Service Bus settings and pass request cancellation to the provider. Accept only target names and limit from the client. A separate read-only endpoint avoids coupling SQL availability to broker access.
- Reuse the CLI validation rules and sanitized diagnostics. Render the sample beside the timeline and compare IDs locally. Merging records into SQL history would imply completeness and ordering that a peek cannot establish.

## Risks / Trade-offs

- A delayed response can associate results with the wrong selection. Reuse the planned web request handling fix and test reversed response order.
- A bounded sample can miss retries and older messages. Show the selected target and limit, and label an unmatched sample explicitly.

## Migration Plan

Leave broker access disabled without configuration. Removing the server-side setting restores SQL-only operation.

## Verification follow-ups

Use AbortController for each independent request. Check the signal after asynchronous work because a response can arrive during cancellation. Keep the submitted correlation as the key for the peek component.

Run the same packaged browser check locally and in the integration workflow while the emulator is available. Restrict management and messaging to loopback emulator endpoints. Use a unique queue, bounded waits and a separate receiver to test for locks and settlement. Keep release verification independent of broker availability.
