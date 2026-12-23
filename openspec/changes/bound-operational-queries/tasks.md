## 1. Operational searches

- [x] 1.1 Measure plans and logical reads for recent history, correlation and cleanup before paging.
- [x] 1.2 Implement and test deterministic SQL continuation, filters and truncation through tooling.
- [x] 1.3 Bound broker discovery and report partial inventory in CLI and health.
- [x] 1.4 Verify browser searches, saved links, pagination and safe exports. Document limits.

## Verification

- 1.1 — [SQL baseline](design.md#sql-baseline-before-pagination) records actual plans and logical reads before paging. The temporary database was dropped.
- 1.2 — The SQL tooling project passed 53 tests on local SQL Server. `Lists_SeekPastTiesAndReapplyFilters` traverses all three lists, including tied keys, an intervening insert, case variants, type selection, terminal pages and invalid cursors. `TimelineLimitKeepsMostRecentFragmentsThenReturnsChronologicalOrder` verifies truncation across sources. CLI tests passed 65 including `OutboxList_CanWriteJson` for option forwarding and separate continuation diagnostics.
- 1.3 — Service Bus tooling passed 15 tests including `Inventory_StopsAtEntityOrPageBudget` for the exact limit, overflow and ten-page stop. CLI `Inventory_ReportsPartialResultsAndBoundsHealth` checked standard error, JSON arrays, health truncation and the combined cap. The SDK tests use synthetic pages.
- 1.4 — Tooling Web passed 67 tests. `Lists_ForwardPositionAndTypeButExportsOmitCursorAndPrivateFields` exercises mapped routes with shared endpoint injection. `Administrator_ExportsOnlySafeColumns` and `Denied_NeverReads` cover export projection and access restrictions. React passed 15 tests, including save, copy, reload, remove, UTC and encoded filters, page navigation, export URL, message timeline lookup and incomplete history. TypeScript and Vite built successfully. [Chrome screenshot](search.png) uses synthetic responses from the production client. At 390 px the document width remained 390 px. The CLI and web READMEs describe limits and sensitive filters.

## Local verification

- `python3 eng/verify.py quick` passed in 62 seconds. Offline .NET passed 685, Python runner tests passed 59 and the client passed 15, with zero failures or skips. SQL Server, Azurite, emulator and live Azure fixtures were excluded. Verified the existing browser smoke selector resolves uniquely after relabeling the list correlation field.
- `python3 eng/verify.py release` passed in 66 seconds, including clean and incremental packages, consumer (1 passed, 0 failed or skipped), publish and cleanup.
- `python3 eng/verify.py integration --solution --isolated` passed in 140 seconds alongside active samples. Solution totals were 781 passed, 0 failed and 16 live Azure skips. Required suites passed 4 emulator, 12 SQL acceptance, 51 SQL persistence, 20 SQL tooling and 9 Azurite cases. Isolated teardown passed.
- `python3 eng/verify.py browser` passed against the existing emulator. Chrome verified missing configuration, repeated bounded peeks, correlation highlighting and independent receipt. The harness removed its temporary queue and workspace.
- Strict OpenSpec validation passed. Human coverage assessment and archival remain pending.
