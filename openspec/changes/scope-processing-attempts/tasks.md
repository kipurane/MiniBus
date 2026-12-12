# Tasks

## 1. Attempt scope

- [x] 1.1 Reproduce root resolution with validated DI and test concurrent isolation, handler and saga sharing, retries, cancellation and exceptional exits.
- [x] 1.2 Scope pipeline and terminal service resolution per attempt and pass the adapter suite.
- [x] 1.3 Document scope ownership and check for stale root provider guidance.

## 2. Verification

- [x] 2.1 Verify strict OpenSpec validation and whitespace checks and record test outcomes.

## 3. Review fixes

- [x] 3.1 Preserve primary exceptions and verify separate cleanup diagnostics for handler, cancellation and settlement failures.
- [x] 3.2 Report attempt outcomes after cleanup and verify a single failure after completion or before immediate retry.
- [x] 3.3 Enable sagas explicitly in tests and run the complete adapter suite.

## Verification

The original five [scope tests](../../../tests/MiniBus.AzureFunctions.Tests/MiniBusProcessorTests.Scopes.cs) failed before the fix. DI rejected resolution of ScopeProbe from the root provider. After the initial fix, `dotnet test tests/MiniBus.AzureFunctions.Tests/MiniBus.AzureFunctions.Tests.csproj --no-restore` passed all 79 tests with zero skips.

- `AttemptScope_OverlappingDeliveriesDisposeIndependently` held one handler open while another delivery finished and disposed only its own instance.
- `AttemptScope_ImmediateRetryDisposesBeforeSharingFreshStateWithSagaAndAudit` verified cleanup before retry and a single fresh instance across handler, saga and audit resolution.
- `AttemptScope_CancellationDisposesWithoutSettlementOrRetry` verified one disposal and zero settlement attempts.
- `AttemptScope_PropagatedFailureAwaitsDisposal` verified the original handler exception and async cleanup without settlement.
- The original disposal failure test was expanded during review. All five review cases failed before the follow-up fixes and passed afterward.
- `AttemptScope_DisposalFailurePreservesPrimaryError` verified the original exception instance and separate cleanup warning for handler failure, cancellation and settlement failure.
- `AttemptScope_DisposalFailureRecordsOneFailedAttempt` verified one failed attempt, one duration and no premature completion or retry log after settlement or before a pending retry. A successful settlement kept its completed operation metric.
- The full adapter suite passed 83 tests with zero skips after the review fixes. Saga registration is now enabled explicitly in the saga test. The logging-only test configurations run without saga services.

The adapter README, project guide and documentation site describe the attempt lifetime. The architecture review preserves the original finding with a link to this verification. Strict change validation and whitespace checks passed. The live Azure workflow does not select this adapter test project.
