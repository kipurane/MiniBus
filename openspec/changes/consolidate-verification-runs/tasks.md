# Tasks

## 1. Run evidence

- [x] 1.1 Document and test isolated directories by reusing a base and failing early.
- [x] 1.2 Document and test full aggregation including quick counts, exclusions, cleanup, cancellation and safe failures.
- [x] 1.3 Run local verification with reporting and inspect the generated summary.

## 2. Hosted integration

- [x] 2.1 Record the passing pull request run, revision, required case counts and cleanup.
- [x] 2.2 Require the integration check on main and verify active rules while preserving existing protections.

## Local verification

- The real subprocess fixtures in `eng/test_verify.py` run all seven stages with local stand-ins. They verify an early exit of 42 on the same base after success, prior directory preservation, separate audit stages, blocked preflight predictions, skip counts, filtered exclusions and sanitized output. Missing evidence fails a successful stage. A partial failed TRX and malformed sibling preserve the observed failure and exit 17.
- SIGTERM during the fixture integration process produced 143 after the cleanup marker and report were written. Later stages remained unstarted. The fixture uses no containers.
- With a fresh report base and acceptance disabled, `python3 eng/verify.py full` completed preflight and quick alongside existing Billing services. Quick took 77 seconds, passed 53 Python tests and built the client. The summary and console agreed on 548 .NET passes with zero failures or skips. Five local infrastructure suites and live Azure were filtered out.
- Isolated integration was blocked before startup as requested. No resources required cleanup. Aspire, release and both audits remained unstarted. The supplied path matched the run summary. All three Billing containers and Functions listeners on 7071–7073 remained available. The outer logging shell hit a read-only variable after verification, so the local evidence uses the completed JSON and console results. Separate subprocess tests verified exit codes.

## Hosted verification

- [PR #3 integration run](https://github.com/kipurane/MiniBus/actions/runs/49173620773/job/151269937367) passed on [8099b54](https://github.com/kipurane/MiniBus/commit/8099b541ffee2eedbe9f6683ba23c9d9dad75fd1) using `python3 eng/verify.py integration`. The job verified 4 emulator workflows, 7 SQL acceptance cases, 40 SQL persistence cases, 16 SQL tooling cases and 8 Azurite cases. All 75 passed with zero failures or skips. Billing teardown succeeded. Live Azure remained separate.
- After that run, the [dedicated ruleset](https://github.com/kipurane/MiniBus/rules/29435615) was activated for `refs/heads/main`. The effective branch rules API returned the required check from GitHub Actions app 15368 alongside existing deletion and force-push protections. `gh pr checks 3 --required` returned the matching successful job. No bypass actors were added.
