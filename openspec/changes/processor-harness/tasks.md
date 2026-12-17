## 1. Processor scenarios
- [x] 1.1 Package the real processor with recording transport and settlement and verify optional inbox replay.
- [x] 1.2 Verify injected dispatch and completion failures, timed retry replay and dead-letter details.
- [x] 1.3 Verify manual time and ordered saga completion including late timeout delivery.
- [x] 1.4 Document usage and boundaries and verify the solution and package.

## Verification

The public entry point is `ProcessorHarness.DeliverAsync` in `src/MiniBus.AzureFunctions.Testing`. The named tests below are in `tests/MiniBus.AzureFunctions.Tests/ProcessorHarnessTests.cs`.

- 1.1 — `Duplicate_UsesCommittedInboxOnlyWhenEnabled` verifies one publish with the inbox and two without it, both with two successful completions. `CancelledDelivery_DoesNotDispatchOrSettle` checks pre-cancellation. The harness resolves the Functions processor and uses its normal transport dispatcher with `RecordingBroker` as sender and message actions.
- 1.2 — `FailedDispatch_SchedulesReplayAndCommitsOriginalIdentityOnlyOnSuccess` checks the retry route, new ID, deadline, replay and original deduplication. `FailedRetrySchedule_LeavesDeliveryUnsettledAndAvailableForReplay` verifies failed scheduling and subsequent delivery. `FailedCompletion_PropagatesWithoutRetryAndRedeliveryOnlySettles` verifies the original exception and one publish. `ExhaustedFailure_RecordsDeadLetterDetails` fails a scheduled replay and checks the exhausted reason and final failure description. The replay success test asserts the publish before resubmitting the original.
- 1.3 — `OrderedSaga_UsesManualDeadlineAndIgnoresLateTimeout` checks negative advances, a five-minute deadline, persisted state in a sent command and no further effect from a fresh late timeout ID, with and without the inbox.
- 1.4 — The package README example passed as the only test in a fresh .NET 10 xUnit project referencing the packed harness. Compared all four restored MiniBus archives byte for byte with the local Release feed (review build `0.1.0-harness.2`). The harness archive includes README.md and the net10.0 DLL.
- 1.1 — `RawEnvelopeWithoutId_RedeliveryUsesOneIdentityPerEnvelope` reproduced two publishes before the fix. With the per-scenario fallback ID, redelivery of the same raw envelope publishes once and a separate envelope with the same body publishes independently. The caller’s envelope remains unchanged.
- 1.2 and 1.3 — `ImmediateRetryBudget_ResetsWhenScenarioClockReachesWindow` verifies that the shared budget is exhausted one tick before the deadline and available again at the boundary when constructed with `options.Clock`.

After an initial quick run exposed interference with process-wide telemetry listeners, the harness tests were isolated in an xUnit collection. Final `dotnet test tests/MiniBus.AzureFunctions.Tests --no-restore` passed all 136 including eleven harness cases. Final `python3 eng/verify.py quick` passed 632 .NET, 56 runner and 9 client tests with zero failures or skips and built the client. The offline filter excluded SQL Server, Azurite, emulator and live Azure cases. Preflight found active sample consumers and an unavailable shared Azurite mapping. No local integration or Aspire services were started, and live Azure stayed disabled.

For 1.4, `python3 eng/verify.py release` passed clean (54.16s) and incremental (5.00s) solution packs, CLI and template consumers, publish checks and workspace cleanup. Human coverage assessment remains pending before archival.
