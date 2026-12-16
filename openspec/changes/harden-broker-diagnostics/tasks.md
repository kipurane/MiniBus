## 1. Broker diagnostics

- [x] 1.1 Test public settings routing, asynchronous table, JSON and error output and bounded peek.
- [x] 1.2 Verify absent, partial and zero counts on successful SDK queue and subscription responses.
- [x] 1.3 Cover wrapped failures, busy responses and allowlisted metadata fallbacks.
- [x] 1.4 Update guidance, review the diff and record focused, solution and package checks.

## Verification

- The focused CLI suite passed 55 tests and the provider suite passed 12, with no failures or skips. `MiniBusBrokerCliTests` exercises the public program with an asynchronous writer for valid, empty, missing-setting, invalid and failed commands. The tests cover extra rows beyond the requested limit, both formats, terminal escaping, the five-field allowlist and sanitized busy and wrapped HTTP failures.
- `InventoryResponseTests` reproduced false zeros for both queues and subscriptions with SDK 7.20.1 before the fix. The HTTP fixture covers per-entity partial counts, explicit zero and omitted counts. `InventoryReaderTests` retains unsupported-operation fallback and authorization coverage.
- `DeadLetterReaderTests` checks broker and header correlation, type precedence, blank fields, subject and first enclosed identity, receiver targeting, cancellation forwarding and disposal.
- Read-only local emulator smoke checks succeeded with only the relevant broker setting. Five queues, two topics and one domain-events subscription were listed. The emulator supplied no named active or dead-letter fields. Both counts displayed as unavailable. A one-message billing-queue DLQ peek returned an empty JSON array. No services were started or stopped.
- The full integration suite was not run. Preflight found competing sample consumers and isolated startup requires license acceptance. Live Azure remained disabled.
- `python3 eng/verify.py quick solution` passed 598 .NET tests and 54 runner tests with zero failures or skips. The filter excludes SQL Server, Azurite, emulator workflows and live Azure. PR checks run this selection with an additional emulator skip check.
- `python3 eng/verify.py release` passed all five checks in 86.7 seconds with zero failures or skips and successful cleanup. Reviewed the CLI and provider diffs, SDK fixture, metadata tests and package guidance against the scenarios above.
