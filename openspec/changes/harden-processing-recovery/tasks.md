# Tasks

## 1. Recovery

- [x] 1.1 Reproduce invalid envelope failures, validate before processing and document permanent recovery. Verify audited rejection, propagation and failed audit with processor tests.
- [x] 1.2 Implement and document the shared retry budget. Verify concurrency, renewal, permanent bypass and delayed exhaustion with Core and adapter tests.

## 2. Diagnostics

- [x] 2.1 Filter sensitive headers and support exception and body redaction. Document defaults and verify audit, retry, telemetry and direct delivery with focused tests.
- [x] 2.2 Cover durable header snapshots and optional outbox error redaction. Verify SQL replay, inbox and failure records with SQL Server and document dispatcher configuration.

## 3. Integration

- [x] 3.1 Run the integration script and solution suite, review changes against scenarios and verify OpenSpec and whitespace.

## Verification

- **Permanent failures.** All eleven cases of [InvalidEnvelopeAuditsOnceBeforeDeadLetter](../../../tests/MiniBus.AzureFunctions.Tests/MiniBusProcessorRecoveryTests.cs) failed before the change. They pass with two immediate retries, a delay and audit enabled. They cover empty and unknown identities, negative, malformed and overflowing counters, invalid limits, a malformed flag, an empty Blob name and a negative length. Each asserts one attempt, a minimal audit before one settlement and no payload read, deserialization or schedule. [DeadLettersWhenMessageTypeMetadataIsMissing](../../../tests/MiniBus.AzureFunctions.Tests/MiniBusProcessorTests.cs) checks the permanent reason. MissingIdentityAndIdsCanBeAuditedButWriterFailurePreventsSettlement covers fallback identifiers and a failed writer. PermanentFailurePropagatesWithoutSettlementOrDeadLetterPolicy covers both propagation paths.
- **Review correction.** Both CommittedDuplicateSkipsRetiredIdentityEvenWithAuditing cases initially failed when validation preceded the inbox. They now pass with a valid reference and with malformed metadata. InboxOutageSchedulesOnlyRoutableMessages checks routing and audit when a session cannot open, for both known and unknown contracts.
- **Outage budget.** The [Core tests](../../../tests/MiniBus.Core.Tests/RecoverabilityDecisionMakerTests.cs) passed with 32 concurrent decisions, three immediate retries, 29 delays and renewal at one minute. A marked exception bypasses the budget. InvalidAttemptsCannotExtendRetriesOrIndexOutsideDelayList checks independent policy callers. StorageOutageUsesBudgetThenSingleDelayAndRedactsFailures processes a scheduled copy through the processor and verifies three reads, one schedule and one final dead-letter across both deliveries.
- **Diagnostics.** All 108 Functions tests passed with `dotnet test tests/MiniBus.AzureFunctions.Tests --no-restore -m:1`. The outage case checks retry headers, audit, logs, traces and dead-letter descriptions. RedactedPropagationKeepsOriginalExceptionAndOmitsTraceStatusText checks propagation and trace status. RedactsQueuedFailureAndCredentialsWithoutChangingHandlerHeaders verifies successful audit, body suppression and handler access.
- **Direct and SQL delivery.** [OutgoingMessageMetadataTests](../../../tests/MiniBus.AcceptanceTests/OutgoingMessageMetadataTests.cs) covers new direct siblings, exception header casing, a retry after send and application header preservation. Tier2_OutgoingMessageMetadata_ClaimCheckedRetryPreservesSiblingIdentityOnSqlReplay checks the SQL inbox snapshot and each replayed send, publish and schedule. [OutboxStore_RedactedFailureStoresOnlyExceptionTypeAndPreservesBackoff](../../../tests/MiniBus.Persistence.Sql.Tests/SqlServerIntegrationTests.cs) checks LastError, attempts, claim release and backoff. The default failure detail test also passed.
- **Infrastructure.** After the duplicate correction, `./eng/test-integration.sh` verified 75 required tests on the running Billing stack and local Testcontainers. Four Service Bus emulator, seven SQL acceptance, 40 SQL persistence, 16 SQL tooling and eight Azurite cases passed with no skips. [Integration CI](../../../.github/workflows/integration.yml) runs those fixtures on pull requests, merge groups, main pushes and manual dispatch. The workflow excludes the Core, adapter and direct delivery tests. The [live workflow](../../../.github/workflows/live-azure-servicebus-tests.yml) is manual.
- **Solution and review.** The final `dotnet test MiniBus.sln -m:1` run with Podman passed 621 tests with zero failures and no class exclusions. Eleven live Azure Service Bus tests skipped without opt-in. Restore reported existing sample AppHost warnings for Aspire.Hosting.AppHost and MessagePack. Reviewed the revised diff and new files against the scenarios, including duplicate handling, propagation, concurrent budget use, stored headers and settlement ordering. Strict change validation, local link checks and `git diff --check` passed.
