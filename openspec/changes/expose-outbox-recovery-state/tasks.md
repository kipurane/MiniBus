## 1. Recovery inspection

- [x] 1.1 Test and implement SQL recovery filters, timing, unknown expiry and safe failure summaries.
- [x] 1.2 Expose lease settings and recovery fields in CLI and web, including browser filtering and detail selection. Test and document usage.
- [x] 1.3 Verify the solution with isolated services, quick checks and packaging. Capture browser evidence.

## Verification

- 1.1 — `SqlMiniBusToolingReader.ExecuteOutboxAsync` uses one SQL clock and classifier before TOP. `Outbox_RecoveryFiltersMatchRowsBeforeLimitAndRespectLease` checked all seven states plus legacy Failed, retained retry dates on claims, known and missing leases, timing fields and error redaction. All 17 SQL tooling integration tests passed.
- 1.2 — `Outbox_ReportsMissingOrInvalidLeaseBeforeOpeningSql` checked missing and invalid CLI configuration. `OutboxList_CanWriteJson` checked the readable status alongside the original status. `DetailEndpoint_ReturnsMatchingRecordOrNotFound` checked web filtering and quarantine diagnostics. All 58 CLI and 39 Web tests passed. The App.test.tsx outbox test checked unknown expiry, server filtering, selection reset, retry time and failure code. The CLI, SQL and Web package READMEs describe schema 005 and the lease settings. Reviewed CLI and web configuration through to the SQL reader.
- 1.3 — `./eng/test-integration.sh --isolated --solution` passed in 195 seconds with 730 passed, 0 failed and 11 live Azure skips. Required suites passed with 4 emulator, 12 SQL acceptance, 47 SQL persistence, 17 SQL tooling and 9 Azurite cases. Isolated resources were removed. Chrome displayed [all seven states](outbox.png) using synthetic API responses in the production build. Selecting Expired claim showed the expired flag.
- 1.3 — `python3 eng/verify.py quick` passed 641 .NET, 59 runner and 10 client tests with no failures or skips and built the client. The offline filter excluded the five infrastructure suites above and live Azure. `python3 eng/verify.py release` passed all five checks in 122 seconds with successful cleanup and no failed, skipped or blocked checks.
