# Tasks

## 1. Billing

- [x] 1.1 Add and document the generated input and verify manual settlement metadata, retry destination and compiled worker grants.
- [x] 1.2 Prove seven-day scheduling, accelerated SQL dispatch, matching completion and safe repeat and unmatched settlement through the emulator.

## Verification

- 1.1 — `BillingTriggerTests.Worker_ExposesOnlyGeneratedManualSettlementInputs` first failed with two inputs. After adding `BillingTimeouts` in BillingTriggers.cs, the compiled worker and Debug functions.metadata expose three generated inputs, including one manual-settlement ServiceBus binding on billing-timeouts. `PaymentTimeout_RetriesOnTimeoutQueue` verifies the registered scheduled route also handles delayed retries. The sample and infra READMEs document Listen and Send ownership.
- 1.1 — `python3 -m unittest discover -s infra` passed all 8 tests with Bicep, including `test_profiles` checking the worker grant loop for billing-queue and billing-timeouts. The dispatcher retains Send. Hosted access and propagation remain under P0.
- 1.2 — Ran the integration runner's isolated stack with `dotnet test tests/MiniBus.AcceptanceTests --filter 'FullyQualifiedName~BillingTriggerTests|FullyQualifiedName~BillingTimeouts_'`. All 4 passed in 3 seconds, none skipped. `BillingTimeouts_CompletesOnlyMatchingInvoiceOnce` checks two seven-day SQL schedules, advances one to three seconds, drains the timer, verifies broker identity and settlement, and checks completion and PaymentTimedOut while the other row version stays unchanged. Same-ID replay, late delivery and unknown invoice each settle with unchanged versions and outbox count. The inbox records each unique ID once. The test invokes the generated method with real receiver actions. It does not wait seven days or launch a Functions host.
- 1.1 and 1.2 — `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed in 167 seconds with 950 passed, 0 failed, 17 live Azure tests skipped, no filters or blocked suites. Verified all 13 emulator, 15 SQL acceptance, 57 SQL persistence, 22 SQL tooling and 10 Azurite cases. Teardown passed. The PR integration workflow requires the emulator suite. Hosted CI and human coverage review remain pending.
- 1.2 review follow-up — After the solution run, strengthened the test to check both invoices start active, timer dispatch preserves their versions and exactly one version changes on delivery. Shared the readiness checks and documented the fresh broker requirement in the acceptance README. Both reviewers rechecked the changes. Repeated the focused isolated run with BillingTriggerTests, BillingTimeouts_, GeneratedPipeline_ and RollingUpgrade_ filters. All 8 passed in 39 seconds with no failures or skips and successful teardown.
