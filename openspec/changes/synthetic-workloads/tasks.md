# Tasks

## 1. P1 Smoke and demo profiles

- [ ] 1.1 Add the runner and versioned workload planner. Test repeated seeds and origins, changed seeds, 20 and 1,000 input defaults and invalid arguments before startup.
- [ ] 1.2 Wire isolated targets, readiness and cleanup. Exercise real subprocess success, failure, timeout and cancellation alongside existing consumers. Verify cleanup failure reporting, secret redaction and continued availability of shared services.
- [ ] 1.3 Run smoke through Billing and Inventory. Document and execute the command, checking retry and duplicate attempts against independently counted invoice and reservation effects. Verify demo plans expose linked example IDs.

## 2. P1 Historical data

- [ ] 2.1 Load demo and realistic histories into disposable SQL with dispatch disabled. Verify the default 50,000 realistic inputs, configurable date ranges, customer skew, payload variation, outbox retry states and active, completed and timed-out workflows against the plan.
- [ ] 2.2 Document and run a bounded interactive Tooling session. Test filters, page boundaries and example timelines against expected records. Confirm no sends, stable rows and cleanup on stop and expiry.

## 3. P2 Live workloads

- [ ] 3.1 Extend local benchmark scheduling to sample hosts. Test rate, concurrency, payload distribution, burst and steady arrivals, warm-up exclusion and the 100,000 input default.
- [ ] 3.2 Document and exercise live retries, duplicates, dead letters and recovery. Verify per-input reconciliation rejects missing and repeated effects with equal aggregate totals and fails on drain timeout.

## 4. P2 Reports and baselines

- [ ] 4.1 Emit versioned reports with settings, revision, environment, outcomes and cleanup. Check throughput, latency percentiles, backlog, drain, retries, suppression, failures, SQL and API timings, memory and allocations against known samples. Test unavailable values and historical mode labels.
- [ ] 4.2 Document baseline capture and comparison. Verify deltas from compatible reports and reject mismatched profiles, environments, definitions, failed or incomplete runs.

## 5. P3 Stress and soak

- [ ] 5.1 Add bounded stress runs with a consumer pause. Verify the million-input default, bounded concurrency, missed arrivals, peak backlog, recovery time and deadline handling with a controlled interruption.
- [ ] 5.2 Add duration-based soak runs and periodic measurements. Execute documented stress and soak examples, checking time series, stopped arrivals, final reconciliation and cleanup after completion and cancellation.

## Verification

Record evidence by task ID using the [review checklist](../../review-checklist.md). Implementation and human coverage review are pending.
