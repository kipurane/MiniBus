# Tasks

## 1. Local directory

- [x] 1.1 Validate optional windowed activity and test local reads, bad input and shared denial.
- [x] 1.2 Implement combined search and filters in both layouts and test exact joins, incomplete and missing evidence, inactivity and reset.
- [x] 1.3 Document configuration and verify the browser, client build and package.

## Verification

- 1.1 — `dotnet test tests/MiniBus.Tooling.Web.Tests --no-restore` passed 80 tests with zero failures or skips in 3 seconds. CatalogActivity_RequiresCompleteWindowAndUniqueScopedCounts exercised /api/tooling/catalog/activity with distinct environments, missing configuration, unreadable and malformed files, duplicate pairs, invalid identifiers, missing fields, inconsistent counts and reversed, ambiguous or future windows. SharedToolingTests.Denied_NeverReads guards the setting for shared administrators. ApiSurface_RejectsAnonymousRequestsOnEveryRouteByDefault covers all 17 routes.
- 1.2 — `npm test` passed 23 tests with zero failures or skips. App.test.tsx “filters the same directory” checks delayed activity, case and environment isolation, complete and truncated zero, failures, absent rows, owner and endpoint search, independent refinements, layout persistence and reset. “keeps declarations searchable” checks both 404 and 503. Both reviewers confirmed revised filter assertions. Standards review also confirmed shared key construction and unavailable search. Spec review confirmed explicit UTC validation.
- 1.3 — `npm run build` passed. Chromium opened the local dashboard with synthetic catalog and activity files configured as in the Tooling Web README. Four rows appeared in each layout ([grouped](../../../docs/images/tooling-catalog-grouped.png), [flat](../../../docs/images/tooling-catalog-flat.png)). At 375px the document measured 375px and critical + Failures selected only Inventory with 16 attempts and two failures. Browser and local host stopped. Pages source in docs/index.html.
- 1.1–1.3 — `python3 eng/verify.py quick` passed 877 offline .NET, 96 Python and 23 client tests plus the client build, zero failures or skips. The offline selection excludes SQL Server, Azurite, Service Bus emulator and live Azure tests. No integration run for this local file and browser change. `python3 eng/verify.py release` passed all five checks including clean and incremental packaging and publish in 45 seconds with zero failures or skips. Cleanup passed. The PR workflow includes quick and release. Hosted results and human coverage assessment remain pending.
