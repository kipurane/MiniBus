# Design

## Context

The adapter currently catches completion exceptions alongside pipeline errors. The same exception type can arise during dispatch or settlement, so filtering by exception type cannot identify when it is safe to retry.

## Goals / Non-Goals

Preserve commit and audit ordering, existing handler recovery and the single-attempt overload. Leave retry routing, inbox policy and lock renewal unchanged.

## Decisions

- Catch recoverable errors only around pipeline execution. After deciding the outcome, use a common path for audit and settlement within the attempt's diagnostic scope. Only an immediate retry starts another attempt.
- Keep the audit record as the processing decision. A second audit write after settlement would introduce another failure point. Record operation results independently in metrics and attach them to terminal logs and traces. Count a scheduled copy once even if completing the original fails.
- Set manual settlement on each trigger so the choice travels with the wrapper and leaves unrelated functions alone.

## Risks / Trade-offs

- Ambiguous broker acknowledgement → propagate the exception and retain inbox protection and idempotent downstream effects on redelivery.
- Existing apps keep their hand-written bindings → document the attribute and rebuild generated apps. Rolling back the processor restores the previous retry risk.
