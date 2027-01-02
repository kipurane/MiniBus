## 1. Endpoint pages

- [x] 1.1 Implement and test stable local navigation, dependencies, settings and optional activity.
- [x] 1.2 Bind providers and test scoped records for durable, direct and producer endpoints including ambiguous and shared cases.
- [x] 1.3 Document bindings, capture an example and verify client and package.

## Verification

- 1.1 — App.test.tsx “links exact catalog identities” checks the encoded directory and map links, follows the dependency to Inventory during an activity outage and checks handlers, session and dispatcher. “opens the owned” checks the exact activity interval, failures and truncation with another environment present. “withholds links on conflict” verifies variant display and unknown endpoint rejection.
- 1.2 — “opens the owned” verifies inbox, outbox and active saga requests. “limits inbox-only”, “opens only the direct consumer” and “withholds unowned records” cover queue and subscription requests, explicit peek, producer, competing consumer and environment mismatch. “labels the shared environment” checks fallback. Session_ReportsScope and Session_ReportsOnlyConfiguredLocalBindings cover shared exclusion, configured and missing providers, startup snapshots and connection detail exclusion.
- 1.3 — Tooling Web README documents provider scope. Chrome with built assets and synthetic responses opened Billing from the directory and reloaded the bookmark. At 375px, opening the queue sample then following Inventory to its subscription shortcut kept the document width at 375px. Browser closed. [Desktop example](../../../docs/images/tooling-endpoint.png) appears in docs/index.html.
- 1.1–1.2 — Final focused runs passed 87 tests with `dotnet test tests/MiniBus.Tooling.Web.Tests --no-restore` and 40 tests with `npm test`, zero failures or skips. `npm run build` passed. Both reviewers rechecked “shows one attempt” for the missing binding fallback and singular count. No outstanding findings. Human coverage assessment pending.
- 1.3 — `python3 eng/verify.py quick` passed 884 offline .NET, 96 Python and 40 React tests and the build. `python3 eng/verify.py release` passed all five checks including clean, incremental and publish in 47 seconds with successful cleanup. No failures, skips or blocked stages in either run. Quick excludes SQL Server, Azurite, emulator and live Azure fixtures. This web change reuses existing provider reads. No live services or end-to-end Showcase milestone run. PR CI includes quick and release. Hosted results unverified.
