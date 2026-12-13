# Tasks

## 1. Run evidence

- [x] 1.1 Document and test isolated directories by reusing a base and failing early.
- [x] 1.2 Document and test full aggregation including quick counts, exclusions, cleanup, cancellation and safe failures.
- [x] 1.3 Run local verification with reporting and inspect the generated summary.

## 2. Hosted integration

- [ ] 2.1 Record the passing pull request run, revision, required case counts and cleanup.
- [ ] 2.2 Require the integration check on main and verify active rules while preserving existing protections.

## Local verification

- The real subprocess fixtures in `eng/test_verify.py` run all seven stages with local stand-ins. They verify an early exit of 42 on the same base after success, prior directory preservation, separate audit stages, blocked preflight predictions, skip counts, filtered exclusions and sanitized output. Missing evidence fails a successful stage. A partial failed TRX and malformed sibling preserve the observed failure and exit 17.
- SIGTERM during the fixture integration process produced 143 after the cleanup marker and report were written. Later stages remained unstarted. The fixture uses no containers.
- With a fresh report base and acceptance disabled, `python3 eng/verify.py full` completed preflight and quick alongside existing Billing services. Quick took 77 seconds, passed 53 Python tests and built the client. The summary and console agreed on 548 .NET passes with zero failures or skips. Five local infrastructure suites and live Azure were filtered out.
- Isolated integration was blocked before startup as requested. No resources required cleanup. Aspire, release and both audits remained unstarted. The supplied path matched the run summary. The shell logging wrapper used a read-only zsh variable after verification, so the command status was verified through the stage evidence and subprocess tests.
