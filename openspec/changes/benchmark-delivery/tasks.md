## 1. Delivery benchmark

- [x] 1.1 Run the isolated direct and durable matrix and report all measurements.
- [x] 1.2 Verify retry, settlement and persisted effects, failure propagation and cleanup.
- [x] 1.3 Document reproduction, baseline and interpretation limits.

## Verification

- **1.1** — Ran `ACCEPT_EULA=Y python3 eng/benchmark_delivery.py` in Release on macOS arm64. The final run exited zero. Checked all 24 JSON rows for unique combinations of load, path, workers and key distribution, 100 operations per row, ordered positive percentiles, positive allocation, throughput and recovery values and consistent pool wait totals. See the [complete matrix](../../../docs/delivery-benchmark.md#local-baseline).
- **1.2** — `Workload.RunAsync` awaited 2,408 settlements across the measured cases. `FaultSender.Verify` checked both retries in each fault case. `Consumer.VerifyAndCountDuplicateEffectsAsync` checked per-input commits and read back 2,400 saga increments. Eight duplicate deliveries were suppressed, with zero lock losses and zero duplicate effects. No lock expiry was forced. The disposable stacks were removed and the existing Billing containers remained up. `python3 eng/test_integration_runner.py` passed 29 tests including `test_delivery_benchmark_failure_propagates_after_isolated_cleanup` and `test_delivery_benchmark_timeout_propagates_after_isolated_cleanup` (real child exit 7 and real timeout after readiness, simulated Compose), cancellation and cleanup failure cases.
- **1.2** — `AzureServiceBusTransportTests.BenchmarkSender_RejectsLateReplayAfterExpectedSettlement` failed before the fix and passed afterward. It verifies one accepted send against one settlement, then detects a second successful send with no additional settlement. `Workload.RunAsync` now reconciles counts after dispatch and receive both finish.
- **1.3** — Checked the documented command against the final run and transcribed its results into the [guide](../../../docs/delivery-benchmark.md). An exploratory run hit emulator throttling. The reported run spaces cases four seconds apart. Measurements cover in-process workers and local services only. CI runs the Python runner tests. The timing matrix is opt-in.

### Local verification for 1.1–1.3

- `python3 eng/verify.py quick solution` passed 747 .NET and 70 Python tests with no failures or skips. The offline selection excludes infrastructure fixtures and live Azure.
- `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated --solution` passed 851 tests in 101 seconds with no failures. All 104 required local cases ran. Only the 17 opt-in live Azure cases skipped. Cleanup passed and the existing Billing stack remained running.
- Both independent reviews rechecked the fixes. Human coverage assessment and archival remain pending.
