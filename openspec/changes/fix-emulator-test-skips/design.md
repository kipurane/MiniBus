# Design

## Context

The acceptance project uses xUnit 2.9.2 with the 2.8.2 VSTest adapter. It reports exceptions from the asynchronous prerequisite checks as failures. The integration runner independently checks readiness and test results.

## Goals / Non-Goals

Preserve the existing probes, explicit connection override, timeouts and test identities. Avoid probing services during discovery, including when a filter excludes this fixture. Keep live Azure and production packages untouched.

## Decisions

- Use the xUnit v2 SkippableFact extension in the acceptance project. This keeps prerequisite checks asynchronous at execution time. Moving the checks into attribute constructors would block discovery on sockets, process inspection and a broker query.
- Keep the existing workflow-specific gates. Only explicit prerequisite failures produce a skip. Leave assertion, authentication and unexpected transport errors visible.
- Exercise the installed adapter on the infrastructure-free CI worker before any services start. Inspect the TRX for all expected names and skipped outcomes and feed it to the same verifier used by the required job. A successful test exit alone could hide absent tests.

## Risks / Trade-offs

- A new test dependency could change discovery. Check the real adapter with the broker offline and the full integration command against the running stack.
- Service availability can change after the probe. Preserve failures during workflow execution so delivery regressions remain visible.
