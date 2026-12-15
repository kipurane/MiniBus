# Tasks

## 1. Local web API

- [ ] 1.1 Confirm the CLI diagnostics fixes and web stale-response regression checks pass before extending the UI. Document opt-in server settings and test broker-only, SQL-only and combined configurations.
- [ ] 1.2 Expose a read-only peek through the shared reader. Test queue and subscription targets, default and boundary limits, invalid requests making no provider call, cancellation and repeated peeks without settlement.
- [ ] 1.3 Verify the metadata allowlist, absence of mutating routes and sanitized failures with API tests covering empty, denied, missing and unreachable destinations.

## 2. Timeline comparison

- [ ] 2.1 Display the requested sample separately and document its limits. Test matching, missing and unrelated IDs, no results and unavailable sources while keeping SQL usable.
- [ ] 2.2 Test reversed successes and failures across target and correlation changes. Verify only the current selection appears and no mutation controls exist.
- [ ] 2.3 Run `python3 eng/verify.py quick` and `python3 eng/verify.py release`. Smoke-test the packaged UI with and without broker configuration and record results.
