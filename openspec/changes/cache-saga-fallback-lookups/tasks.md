## 1. Saga lookup

- [x] 1.1 Test repeated misses and derived matches, distinct order, exact precedence, eviction and concurrent registration through SagaRegistry.
- [x] 1.2 Implement bounded snapshot-local reuse and run Core tests.
- [x] 1.3 Record before and after results for exact, derived and missing types at 1, 16 and 64 mappings and verify the solution.

## Verification

- 1.1 — `dotnet test tests/MiniBus.Core.Tests --no-restore --filter FullyQualifiedName~SagaRegistryTests` passed all four cases. Before implementation both repeated-result assertions failed. `Lookup_ReusesDistinctFallbacksUntilExactRegistration` checks overlapping mappings, order and exact precedence. `Lookup_EvictsAtCapacityAndRecomputesMatches` checks miss reuse, retention through 64 keys and recomputation after overflow.
- 1.1, 1.2 — `Lookup_ConcurrentReadersObserveRegistrationsAfterCachedMiss` covers multiple readers and a warmed miss. `Lookup_InFlightMissCannotPopulateNewSnapshot` pauses an old reader across publication and checks both results. `SagaRegistryState.GetFallbackMatches` bounds insertion under a lock and keeps results local to the state captured by `GetDefinitionsForMessage`.
- 1.3 — The [Release comparison](../../../docs/performance-review.md#saga-lookup-before-and-after) reports all nine combinations across three fresh processes per version. At 64 mappings warm derived matches fell from 1,131.8 to 9.7 ns and misses from 1,198.1 to 9.4 ns. Both allocated zero bytes per warm lookup.
- 1.2, 1.3 — `python3 eng/verify.py quick` passed 743 .NET tests including 95 Core, 68 runner tests and 15 client tests, with zero failures or skips. The offline filter excluded live Azure, emulator Billing, SQL acceptance, SQL persistence and tooling integration, and Azure Storage integration. No service lifecycle or persistence behavior changed.
- 1.3 — `python3 eng/verify.py release` passed with Node 24.24.0 after the prerequisite check rejected Node 26. The packaged consumer test passed with no failures or skips and the temporary release workspace was removed.
