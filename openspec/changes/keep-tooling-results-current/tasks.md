## 1. Browser results

- [x] 1.1 Clear obsolete list state and verify reversed successes and failures across rapid navigation.
- [x] 1.2 Isolate submitted timelines and verify repeat searches, competing responses and independent errors.
- [x] 1.3 Use the full inbox identity and verify selection across endpoints sharing a message ID.
- [x] 1.4 Run client regressions in quick verification, update guidance and check release packaging.

## Verification

The five React DOM regressions in [App.test.tsx](../../../src/MiniBus.Tooling.Web/ClientApp/src/App.test.tsx) failed against the original behavior. All five passed with Node 24 in `python3 eng/verify.py quick client` after the fix.

- 1.1 — In App.tsx, React remounts RecordList when the view changes. “clears rows and selection” verified immediate removal. “ignores late rows and errors” returned to Inbox and delivered an outdated error and success after the current result.
- 1.2 — App.searchTimeline checks latestSearch on success and failure. “keeps the newest timeline” verified repeated and competing IDs, a late failure and clearing on resubmission. “keeps current errors independent” verified a late success after failure and separate resets on navigation and search.
- 1.3 — recordKey encodes the endpoint and message ID as a pair. “uses distinct keys and details” selected Billing and Inventory for the same ID with correct details and no React duplicate key warning.
- 1.4 — The existing verify.yml client job calls quick client. eng/test_verify.py checks npm test runs between install and build. Updated the root and Web READMEs and architecture review. Local `python3 eng/verify.py quick` passed 54 runner and 598 offline .NET tests with zero failures or skips before two added URL assertions failed because the fetch stub lacked call tracking. After wrapping it in vi.fn, the affected quick client stage passed the locked install, 5 tests, TypeScript and Vite with no skips. The offline filter excluded SQL Server, SQL tooling and acceptance, Azurite, emulator and live Azure tests. No local services were started.
- 1.4 — `python3 eng/verify.py release` passed clean (31.03s) and incremental (4.39s) packs, consumer checks, published web assets and rejection of an inconsistent lockfile. The release copy preceded the test-only spy adjustment. `python3 eng/verify.py audit npm` reported zero affected packages.

## Hosted verification

Task 1.4 passed on [PR #14](https://github.com/kipurane/MiniBus/pull/14) at `dff45b40dc7dbadfc85dc151403d85835d7a79e5`. All four workflows succeeded.

- [Pull request checks](https://github.com/kipurane/MiniBus/actions/runs/49920287903)
- [Integration tests](https://github.com/kipurane/MiniBus/actions/runs/49920288101)
- [Dependency audits](https://github.com/kipurane/MiniBus/actions/runs/49920288132)
- [SQL package consumer](https://github.com/kipurane/MiniBus/actions/runs/49920288231)

Human coverage review remains pending before archival.
