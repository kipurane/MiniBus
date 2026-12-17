## 1. Processor scenarios
- [x] 1.1 Package the real processor with recording transport and settlement and verify optional inbox replay.
- [x] 1.2 Verify injected dispatch and completion failures, timed retry replay and dead-letter details.
- [x] 1.3 Verify manual time and ordered saga completion including late timeout delivery.
- [x] 1.4 Document usage and boundaries and verify the solution and package.

## Verification

The public entry point is `ProcessorHarness.DeliverAsync` in `src/MiniBus.AzureFunctions.Testing`. The named tests below are in `tests/MiniBus.AzureFunctions.Tests/ProcessorHarnessTests.cs`.

- 1.1 — `Duplicate_UsesCommittedInboxOnlyWhenEnabled` verifies one publish with the inbox and two without it, both with two successful completions. `CancelledDelivery_DoesNotDispatchOrSettle` checks pre-cancellation. The harness resolves the Functions processor and uses its normal transport dispatcher with `RecordingBroker` as sender and message actions.
- 1.2 — `FailedDispatch_SchedulesReplayAndCommitsOriginalIdentityOnlyOnSuccess` checks the retry route, new ID, deadline, replay and original deduplication. `FailedRetrySchedule_LeavesDeliveryUnsettledAndAvailableForReplay` verifies failed scheduling and subsequent delivery. `FailedCompletion_PropagatesWithoutRetryAndRedeliveryOnlySettles` verifies the original exception and one publish. `ExhaustedFailure_RecordsDeadLetterDetails` checks reason and description.
- 1.3 — `OrderedSaga_UsesManualDeadlineAndIgnoresLateTimeout` checks negative advances, a five-minute deadline, persisted state in a sent command and no further effect from a fresh late timeout ID, with and without the inbox.
- 1.4 — The package README example passed as the only test in a fresh .NET 10 xUnit project referencing the packed harness. Compared all four restored MiniBus archives byte for byte with the local Release feed (version `0.1.0-harness.1`). The harness archive includes README.md and the net10.0 DLL.

After an initial quick run exposed interference with process-wide telemetry listeners, the harness tests were isolated in an xUnit collection. Final `dotnet test tests/MiniBus.AzureFunctions.Tests --no-restore` passed all 134 including nine harness cases. Final `python3 eng/verify.py quick` passed 630 .NET, 56 runner and 9 client tests with zero failures or skips and built the client. The offline filter excluded SQL Server, Azurite, emulator and live Azure cases. Preflight found active sample consumers and an unavailable shared Azurite mapping. No local integration or Aspire services were started, and live Azure stayed disabled.

For 1.4, `python3 eng/verify.py release` passed clean (22.27s) and incremental (5.59s) solution packs, CLI and template consumers, publish checks and workspace cleanup. Human coverage assessment remains pending before archival.
