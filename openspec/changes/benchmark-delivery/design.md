## Context

The integration runner owns disposable ports, credentials and teardown. Timing the normal test suite would mix unrelated workflows.

## Goals / Non-Goals

Measure the producer-to-settlement interval with real local dependencies. Keep production dispatch and host settings unchanged.

## Decisions

Reuse isolated_stack and bound the child process. Compare immediate sends with a single SQL dispatcher. Inject faults at the sender boundary to avoid disturbing existing services. Count effects using transactionally updated saga data and reserve each logical ID through the inbox. Measure contention for a bounded consumer connection pool separately from transport latency.

## Risks / Trade-offs

Emulation, process-wide GC counters and local scheduling limit comparisons. Report workload parameters, warm-up and faults alongside observations. Avoid timing assertions in CI.
