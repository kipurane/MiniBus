# Design

## Context

The [delivery benchmark](../../../docs/delivery-benchmark.md) controls transport and SQL directly. The [Aspire workflow](../../../samples/MiniBus.Samples.AppHost/README.md) also runs the Functions hosts. These paths measure different work. Preserve both existing commands and label the execution path in every result.

## Goals / Non-Goals

Provide a repeatable local smoke check, browsable history and comparable measurements. Exclude production targets, hosted capacity claims, runtime configuration changes and automatic performance gates.

## Decisions

1. **Share the plan across profiles.** Use a Python entry point under eng for lifecycle management and a .NET generator for sample contracts and serialization. Derive each input from a versioned seed and ordinal so concurrency does not change the plan. Record a UTC origin and relative schedule. Count original commands separately from redelivery attempts and downstream operations. Generate in batches to bound memory. A static SQL dump would couple scenarios to one schema and volume.
2. **Start small.** Run smoke through sample processors with controlled retries and duplicate delivery. Use demo for interactive history. Print example correlation IDs and keep the read-only Tooling session available until explicit stop or timeout. Extend demo to realistic with a configurable day range, uneven customer distribution, varying payload sizes and bursts.
3. **Keep historical writes isolated.** Apply shipped SQL scripts in filename order, populate linked rows in batches and start only readers. Represent failed attempts using retry metadata and completed or timed-out workflows using supported saga and message records. Verify results against the plan. Reserve actual dead-letter and recovery checks for live traffic because SQL rows cannot establish broker state.
4. **Reuse local orchestration.** Follow eng/benchmark_delivery.py for disposable services and eng/verify_aspire.py for readiness and host wiring. Resolve owned endpoints once for every child and probe. Fail closed on missing targets. Respect existing license checks. Stop producers before consumers and remove owned resources in a bounded cleanup path.
5. **Measure the full live path.** Extend the benchmark's scheduling and reconciliation techniques to the hosted local sample. Record scheduled arrival to first successful settlement per logical input, separately reporting terminal failures. Exclude setup and warm-up. Divide completed logical inputs by elapsed time including drain. Sample backlog and process memory over time. Scope allocations to measured processes. Compare reports only when mode, workload, runtime, hardware and metric definitions match.

## Risks / Trade-offs

- Large runs can exhaust local resources. Require explicit selection, finite deadlines and bounded in-flight work. Report missed arrivals and partial results.
- Emulator timing varies across machines. Record environment details and repeat runs before interpreting changes.
- Fault injection can distort measurements. Label the disruption interval and report recovery independently from steady traffic.

## Migration Plan

Ship profiles in backlog order as opt-in engineering commands. Keep existing verification defaults intact. Rollback removes the runner and documentation without a database migration.
