# Tasks

## 1. Pipeline verification

- [x] 1.1 Run steady and burst through generated Billing triggers and timer and reconcile SQL and broker effects.
- [x] 1.2 Verify retries, duplicate settlement and recovery from accumulated work on the emulator.
- [ ] 1.3 Document and run matched Azure comparisons with item 2 and record teardown.

## Verification

- **1.1** — ServiceBusEmulatorBillingWorkflowTests.GeneratedPipeline_DrainsSteadyLoadOncePerInvoice and GeneratedPipeline_DrainsBurstOncePerInvoice run BillingPipelineScenario.RunAsync with 100 distinct IDs each. Generated PipelineInput and PipelineEvents call the processor and complete through the SDK receiver. The tests reconcile handler attempts, 200 inbox rows, broker receipts and reservations, saga keys and dispatched schedule bodies. BillingOutboxDispatcherFunction.Run drains 300 operations then 100 timeouts, each to zero pending.
- **1.2** — GeneratedPipeline_RecoversFromFaultsWithoutRepeatingEffects reuses eng/DeliveryBenchmark/FaultSender. Its Verify checks both sender retries and accepted versus completed deliveries. The test expects index 1 twice on the broker and once in the handler. Index 0 stages work twice with a transient exception on its first attempt. The same effect and drain checks apply after the past-due timer invocation.
- **1.1–1.2** — Before review, focused dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~GeneratedPipeline inside the runner's isolated stack passed 3, failed 0, skipped 0 in 42 seconds. Other fixtures excluded. A prior run missed a receipt and the next case encountered unexpected work. Moved receipt and inventory checks immediately after their timer drain and bounded empty receives by the configured wait. The original cause is unconfirmed. Stack teardown succeeded.
- **1.3** — Open. See docs/hosted-delivery.md for the matched subset, extra fault and deployment plan. Local invocation excludes Functions binding, scheduling and scaling. No approved target, cost controls or item 2 measurements were supplied. No Azure run, comparison or teardown claimed.
- **1.1–1.2** — Before review, ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution (6b1e4956764449e2935feaa1c411624f) passed 926, failed 0, skipped 17 opt-in live Azure tests, no filtered exclusions. All 11 emulator cases including these three, 13 SQL acceptance, 57 SQL persistence, 22 tooling SQL and 10 Azurite cases verified. Cleanup passed, total 190 seconds. The PR integration workflow requires the same fixture by method name. Hosted CI and human coverage review pending.
- **1.1–1.2 final** — Both reviewers rechecked the workload enum, outcome names and duplicate assertions. After each delivery of index 1, the fault case checks a new completion, one handler attempt, one inbox row and three pending operations. Repeated the focused command above (3 passed, 0 failed or skipped, 61 seconds, other fixtures excluded) and the isolated solution command (b158ba4c65ad4d3eb8a7316ea0089ccf, 165 seconds, 926 passed, 0 failed, 17 live Azure skips, no filtered exclusions). All five required fixture counts matched the earlier solution run and both stacks were removed.
