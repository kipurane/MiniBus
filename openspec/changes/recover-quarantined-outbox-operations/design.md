## Context

AttemptCount fences late dispatch results. Quarantine stops claims even after a lease expires.

## Goals / Non-Goals

Release one repaired operation through normal dispatch. Exclude bulk recovery, transport sends from SQL and changes to CLI or browser privileges.

## Decisions

Install an optional DBA script under docs. Grant only procedure execution to named operators trusted for the whole outbox. Use rowversion to detect even changes to payload or routing. Bind preview to the original login and a random ticket. Commit the result and audit together. Preserve attempts so late workers cannot match a reused generation.

## Risks / Trade-offs

Adding rowversion touches the table during deployment. Schedule a maintenance window. The next recorded failure can quarantine again. A prior send may already have succeeded, so reconcile downstream effects before approval.
