## 1. Bounded contexts

- [x] 1.1 Document and test versioned metadata exchange, invalid annotations and unchanged declarations across moves.
- [x] 1.2 Verify local reads across moves and continued denial of shared access.
- [x] 1.3 Document and test local grouped, ungrouped, flat, empty and unavailable views and capture browser evidence.

## Verification

Focused checks passed with zero failures or skips.

- 1.1 — `dotnet test tests/MiniBus.Tooling.Core.Tests --filter FullyQualifiedName~MiniBusEndpointCatalogTests` passed 12 catalog cases. Load_MoveOnlyChangesMetadataForTheExactLogicalEndpoint compares all version 1 declarations with two version 2 contexts after removing annotations. Environment and endpoint persistence keys, durable mode, dispatcher, routes, conflicts and replica counts match. Case variants stay separate. Catalog_RejectsAmbiguousUnknownAndUnsafeMetadata checks independently serialized inputs and export errors. The Tooling Core README shows both overloads.
- 1.2 — `dotnet test tests/MiniBus.Tooling.Web.Tests` passed 71 tests. Catalog_ReadsLocalDeclarationsAndHandlesUnavailableFiles reads the same file across two context assignments, compares declaration variants and checks missing and invalid files. SharedToolingTests.Denied_NeverReads guards the catalog setting for a shared administrator before any file access. Anonymous access remains denied. The shared React test opens the catalog fragment and confirms the inbox request instead.
- 1.3 — `npm test` passed 19 tests and `npm run build` passed. App.test.tsx covers mixed environments, metadata, legacy entries, conflict display, one snapshot across layout switches, and empty versus unavailable catalogs. Both reviewers flagged a context literally named Ungrouped. The mixed regression now distinguishes it from the missing-context label in both layouts and both reviewers confirmed the fix. Chromium opened the local host at `#catalog` with a synthetic version 2 file, counted four items in [grouped](grouped.png) and [flat](flat.png) views and measured a 375px document at a 375px viewport in flat mode. Browser and host stopped. Setup in Tooling Web README and docs/index.html.

Human coverage assessment remains pending.

- 1.1–1.3 — `python3 eng/verify.py quick` passed 859 offline .NET, 96 Python and 19 client tests with zero failures or skips, plus the production build. Infrastructure and live Azure cases were filtered out. The first release copy omitted the untracked Catalog.tsx and failed TypeScript compilation. After staging it, `python3 eng/verify.py release` passed clean and incremental packaging, consumer builds, publish, lockfile checks and cleanup in 49 seconds. PR workflows include quick, release and integration checks. Hosted results unverified.
- 1.1–1.3 — Active shared consumers prompted `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution`. In 152 seconds, 978 passed, 0 failed and 17 opt-in live Azure tests skipped. Verified 13 emulator, 15 SQL acceptance, 58 SQL persistence, 23 SQL tooling and 10 Azurite cases. Cleanup passed. No required local checks remain blocked.
