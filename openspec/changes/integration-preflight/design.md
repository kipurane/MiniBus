## Context

The required runner gates all local fixtures on Billing readiness. Aspire has distinct persistent containers and additional fixed ports.

## Goals / Non-Goals

Predict both workflows independently. Leave isolated launches, test execution and application health verification to separate commands.

## Decisions

Dispatch before normal fail-fast checks to report multiple blockers. Use bounded, captured probes and fixed messages so tool errors cannot disclose settings. Check published TCP mappings and expected container identity before trusting listeners. Share the current-start topology markers with the runner. Report readiness for startup separately from running service health. Exit successfully for a completed report because the two workflows can conflict by design.

## Risks / Trade-offs

A snapshot cannot guarantee future availability or successful Testcontainers pulls. Unknown listeners and failed probes should yield actionable warnings. Assume the default Aspire launch profile and local runtime.
