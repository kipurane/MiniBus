## Context

The provider writes exclusive JSON lines before and after each broker operation. The presenter previously parsed just the final line and checked file existence on rejection.

## Goals / Non-Goals

Support restart without a preview. Keep broker retries, storage format, UI and action contract unchanged.

## Decisions

Use a separate reader interface on the existing provider so consumers can depend on read access alone. Authorize before validating the canonical recovery ID. Check each record against the configured namespace and route, delivery and valid stage transitions. Allow repeated completion attempts after an acknowledged send. Return only a status. Preserve the existing head check and require a matching successful Inventory attempt separately.

## Risks / Trade-offs

Concurrent writes, torn records and storage failures can obscure evidence. Report unavailable and retain the recorded intent. Only clear it on pre-send rejection with a missing file. The journal directory remains trusted and persistent.
