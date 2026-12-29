## 1. Blob read evaluation

- [x] 1.1 Test cancellation, disposal, fresh retry, expiry preservation and deletion on Azurite.
- [x] 1.2 Run both concurrent readers, check contents and cleanup, and publish peak memory, latency and recommendation in the scaling guide.

## Verification

- 1.1 Focused storage project run against local Azurite passed 2/2 with no skips. `AzureStoragePayloadStoreIntegrationTests.OpenRead_CancelledPartialReadAllowsFreshRetryUntilExplicitDeletion` checks the prefix, cancellation across a range boundary, full retry contents, original expiry metadata, buffered reread and missing payload after deletion. A small cached read completed despite cancellation during exploration. `StreamingReaderTests.ReadAsync_DisposesAfterSuccessFailureAndCancellation` checks the prototype releases its input on success, malformed JSON and pre-cancellation. The SDK's CanRead flag stayed true after disposal, so the ownership check uses observable MemoryStream disposal.
- 1.2 The [scaling guide](../../../docs/scaling-on-azure.md#streaming-payload-experiment) records the Release commands, all six runs and the decision to retain buffering. `eng/PayloadBenchmark/Program.cs` compared every decoded array with the source. All 240 timed reads passed, and all six post-deletion container checks found no container. The standalone benchmark is manual. PR quick checks cover the reader unit test and the integration workflow runs the Azurite class. No hosted performance claims.
- 1.1 and 1.2 — `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed 897, failed 0, skipped 17 live Azure cases, no solution filters. Verified 6 emulator, 13 SQL acceptance, 57 SQL persistence, 22 tooling SQL and 10 Azurite integration cases. Owned stack cleanup succeeded. Strict OpenSpec validation passed.
