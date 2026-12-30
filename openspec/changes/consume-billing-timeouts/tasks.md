# Tasks

## 1. Billing payment timeouts

- [x] 1.1 Generate and validate the timeout trigger, test retry routing and compiled worker grants, and update deployment guidance.
- [x] 1.2 Verify the seven-day default, shortened SQL outbox delivery, matching completion and harmless replays and misses on the emulator. Document local coverage.

## Verification

| Task | Evidence | Result |
| --- | --- | --- |
| 1.1 | `BillingTriggers.cs` and `Program.ConfigureServices` register the timeout queue and identity. `Worker_ExposesOnlyGeneratedManualSettlementInputs` failed with two inputs before the change. `BillingTriggerTests`, `SampleHosts_ValidateConfiguredTriggersAndConsumers` and `BillingTimeoutRetry_ReturnsToTimeoutQueue` passed (5 tests). | Debug functions.metadata lists BillingTimeouts on billing-timeouts. The worker validates the saga consumer and a direct scheduler call (without injecting handler failure) sends the retry to the same queue with original identity. |
| 1.1 | `python3 infra/test_stack.py` passed all 8 tests. `TemplateTests.test_profiles` checks the compiled queue list, its binding in main.bicep and the worker role loop in `infra/modules/access.bicep`. | Worker queue access covers billing-queue and billing-timeouts. Reviewed the sample deployment checklist, infrastructure runbook, hosted and scaling guides and Pages example. Live RBAC remains under hosted verification. |
| 1.2 | `BillingTimeout_CompletesOnlyMatchingSagaAfterDispatch` calls `BillingPipelineScenario.VerifyTimeoutAsync` on a disposable schema and local emulator. | The test checked seven days, shortened one due time to three seconds, ran the timer, matched the broker ID and body and settled via the generated function. Only that invoice completed with PaymentTimedOut set. Replays and misses used MiniBusProcessor with recorded settlement. SQL versions and row counts stayed stable across duplicate, completed and unknown cases except for new inbox IDs. The sample README distinguishes this from the quick workflow. |

`ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed in 189 seconds with 950 passed, 0 failed and 17 live Azure cases skipped. All 117 required infrastructure cases passed including 13 emulator cases. No filtered exclusions or blocked suites. Cleanup passed. The PR integration workflow requires the emulator suite. Hosted execution and human coverage review remain pending.

`python3 eng/verify.py quick solution` passed 833 .NET and 90 Python checks with zero failures or skips. Its filter excludes the five infrastructure suites and live Azure.
