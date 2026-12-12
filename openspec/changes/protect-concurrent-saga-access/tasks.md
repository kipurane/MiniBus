# Tasks

## 1. Regression coverage

- [x] 1.1 Exercise simultaneous first invocations and force overlapping creates, saves and completion during cloning.

## 2. Implementation and verification

- [x] 2.1 Protect delegate and property metadata initialization and make snapshot writes conditional.
- [x] 2.2 Verify conflict errors, winner state, reload and terminal behavior in the Core suite and document the concurrency boundary.

## Verification

All 86 MiniBus.Core.Tests cases passed with zero skips using `dotnet test tests/MiniBus.Core.Tests/MiniBus.Core.Tests.csproj --no-restore -p:UseSharedCompilation=false`. The live Azure workflow selects only Service Bus integration tests.

- `SagaInvoker_ConcurrentFirstStartsPersistDistinctSagas` reproduced the delegate dictionary failure before the fix. All eight synchronized starts now persist separate completed records at version 1.
- `InMemorySagaPersistence_OverlappingWritesPreserveWinner` failed in all four cases before the fix. Duplicate creation, competing saves and both orderings of save versus completion now report the expected conflict and reload the winning ID, version and completion flag after caller mutation.
- Review found that the first implementation could clone an already rejected duplicate. `InMemorySagaPersistence_RejectsKnownConflictsBeforeCloning` reproduced the unexpected getter exception and passed after restoring early rejection. It also checks stale save and completion.
- Existing `InMemorySagaPersistence_RejectsCompletionRegression`, `InMemorySagaPersistence_DeepClonesReferenceTypeProperties` and `SagaInvoker_DoesNotInvokeCompletedSaga` passed.
