# Design

## Context

Several projects mix container tests and ordinary tests. The live Service Bus tests already have a category. The integration runner owns the list of five local fixtures and checks readiness.

## Goals / Non-Goals

Keep CI independent of live credentials, container access and license acceptance. Preserve the existing required integration job. Leave release packaging and branch rules unchanged.

## Decisions

- Generate the infrastructure-free filter from the runner's fixture names and the live category. Excluding whole projects would lose direct delivery and local broker adapter coverage.
- Use separate .NET and client jobs so both report failures. Use the existing lockfile and TypeScript/Vite build.
- Add a full solution mode to the current integration command. Reuse its runtime selection, environment cleanup and stack checks. Run projects serially to limit concurrent SQL Server fixtures.
- Keep command pointers in the repository and pipeline planning advice in the backlog skill.

## Risks / Trade-offs

Register new infrastructure fixtures in the shared list. Check the filter against actual test results, including the mixed projects. Local validation cannot establish hosted runner or branch rule status.
