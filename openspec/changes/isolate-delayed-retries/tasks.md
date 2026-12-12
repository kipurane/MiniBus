# Tasks

## 1. Retry identity and routing

- [x] 1.1 Reproduce ID reuse and event fan-out with focused transport tests. Verify stable bounded IDs for replays, different attempts and different queues, safe resolution and unchanged ordinary routes.
- [x] 1.2 Preserve the first inbox key across immediate and delayed attempts. Verify mismatched IDs, duplicate processing and failure before settlement through the processor.
- [x] 1.3 Configure Billing and document the retry queue migration, header changes and remaining delivery limits. Check against sample registration and transport tests.

## 2. Broker verification

- [x] 2.1 Exercise a duplicate-detecting queue and two subscribers with one failing in the local Service Bus emulator. Verify a repeated schedule yields one retry and no second publication.
- [x] 2.2 Cover both scenarios in the opt-in Azure suite. Verify test discovery and gating without secrets and record any live skips.

## 3. Integration

- [x] 3.1 Run the solution tests, check the diff and validate OpenSpec. Record infrastructure coverage and any exclusions.

## Verification

- **Transport.** Before the fix, the scheduler reused the original ID and scheduled an event even without a retry queue. All 46 [transport tests](../../../tests/MiniBus.AzureServiceBus.Tests/AzureServiceBusTransportTests.cs) passed after the fix. `SchedulesCopyWithRetryHeadersAndOriginalMetadata` checks the body, contract and matching new IDs. `ScopesStableAttemptIdsToOriginalAndQueue` checks replay at another due time, a 128-character original, and changes of destination, original or attempt. `RejectsInvalidTargetAttemptBeforeSending` covers zero, negative and malformed numbers. `RetryOverridesCommandAndPreservesPlainScheduledQueue`, `RejectsEventWithoutRetryQueue` and `ThrowsHelpfulErrorWhenDestinationCannotBeResolved` check precedence, conflicts, unsafe topics and missing routes.
- **Processor.** All 74 [adapter tests](../../../tests/MiniBus.AzureFunctions.Tests/MiniBusProcessorTests.cs) passed. Before the fix, `SchedulesDelayedRetryAndCompletesOriginalWhenImmediateRetriesAreExhausted` recorded the broker ID even when the inbox used the application ID. It now preserves the application ID through an immediate retry. `DeadLettersWhenAllRetriesAreExhausted` reports the same logical ID. `MissingEventRetryQueueLeavesOriginalUnsettled` verifies no send, completion or dead-letter. Existing claim-check and settlement tests also passed.
- **SQL and Billing.** [Tier2_DelayedRetry_CommitsOnceUnderTheOriginalInboxKey](../../../tests/MiniBus.AcceptanceTests/ReferenceSolutionAcceptanceTests.cs) passed with SQL Server. Two failed event deliveries scheduled different IDs to Billing's input queue and left no inbox row. The next delivery committed under the original key and the redelivered original skipped the handler. Billing's input trigger forwards the queue to the same processor. The Release packages for Functions and Service Bus both contain the updated retry queue examples.
- **Emulator.** [StableIdentity_RoundTripsThroughEmulatorAndDelayedRetry](../../../tests/MiniBus.AcceptanceTests/ServiceBusEmulatorBillingWorkflowTests.cs) observed one copy after scheduling the same attempt twice within the queue's one-minute duplicate detection window. [DelayedRetry_OnlyReturnsToFailingSubscriber](../../../tests/MiniBus.AzureServiceBus.IntegrationTests/DelayedRetryScenario.cs) completed the healthy subscription once and recovered a failed handler on its private queue. Neither scenario saw another delivery in the three-second observation window.
- **Azure.** The [live workflow](../../../.github/workflows/live-azure-servicebus-tests.yml) selects both `StableIdentity_SurvivesBrokerDeliveryAndDelayedRetry` and `DelayedRetry_OnlyReturnsToFailingSubscriber` with `Category=LiveAzureServiceBus`. The filter discovered all 11 live tests locally and skipped them without opt-in or credentials. Production Azure behavior remains unverified. The repository workflows do not run the local emulator or full solution suite.
- **Integration.** The final unfiltered `dotnet test MiniBus.sln --no-build -m:1` run passed 559 tests including SQL Server, Azurite and all four emulator scenarios. Eleven live Azure tests skipped. A parallel rerun had 16 SQL tooling failures during SQL Server Testcontainers startup. All 53 SQL tooling tests passed on the serial run. The solution build and Release pack passed with existing sample AppHost warnings for Aspire and MessagePack. Strict OpenSpec validation and whitespace checks passed.
