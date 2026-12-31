## 1. Message preparation

- [x] 1.1 Share correlation and header rules in Core, document precedence and test standalone retries.
- [x] 1.2 Prepare replay identity alongside stored payloads, document ownership and compare direct and SQL snapshots and repeated replay in acceptance tests.

## 2. Verification

- [x] 2.1 Verify the solution with isolated services and run quick and release checks.

## Verification

- 1.1 — `dotnet test tests/MiniBus.AzureServiceBus.Tests` passed 70 with zero failures or skips. Before the fix, four of the initial five `DelayedRetryScheduler_ResolvesCorrelationBeforeReplacingDeliveryId` cases failed. The six final cases cover every source in the order documented in the transport README. IDs are opaque strings, with blank values treated as absent. `DelayedRetryScheduler_RejectsMissingIdentityEvenWithCorrelation` verifies rejection before scheduling. Functions and the scheduler call `MiniBusMessageHeaders.ResolveCorrelationId`. Child filtering and SQL producer rejection share `IsRecoveryOrClaimCheckHeader`.
- 1.2 — `dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~OutgoingMessageMetadataTests` passed 3. `ACCEPT_EULA=Y python3 eng/verify.py sql --filter Tier2_O` passed 2 and removed the disposable SQL stack. No failures or skips. `ProcessAsync_DirectDispatchSnapshotsMutablePayloads` and `Tier2_OutboxSnapshotsMutablePayloads` share assertions for missing correlation, original versus current ID, sibling IDs, safe headers, inline send, offloaded publish and scheduled body and due time. `Tier2_OutgoingMessageMetadata_ClaimCheckedRetryPreservesSiblingIdentityOnSqlReplay` checks each dispatch separately against stored bytes, payload IDs and outgoing IDs, unchanged upload count and inbox suppression. Direct retry tests also cover child receipt and recovery after a failed handler.
- 2.1 — After independent standards and spec review, isolated each replay assertion and extended broker fallback and recovery checks. Both reviewers rechecked with no outstanding findings. The focused results above reflect the revised tests. Human coverage assessment remains pending.
- 2.1 — `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed 962, failed 0 and skipped 17 opt-in live Azure tests in 174 seconds including successful cleanup. All required cases ran (13 emulator, 15 SQL acceptance, 58 SQL persistence, 23 SQL tooling, 10 Azurite). Shared workers occupied default ports and were left alone.
- 2.1 — `python3 eng/verify.py quick` passed 843 offline .NET, 96 Python and 16 client tests with no failures or skips. The offline filter excludes the above infrastructure and live Azure cases. Client build passed. The first release copy omitted the untracked Core file and failed clean packing. After staging it, `python3 eng/verify.py release` passed clean and incremental packing, consumers, publish and lockfile checks. No outstanding blocked checks. PR workflows verify quick checks and infrastructure suites separately. Hosted results remain unverified.
