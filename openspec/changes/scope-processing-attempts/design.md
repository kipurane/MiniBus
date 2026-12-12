# Design

## Context

The processor is a singleton. Its cached behaviors retain their constructor provider across calls.

## Goals / Non-Goals

Isolate attempt state while preserving public overloads and settlement ordering. Saga concurrency control and changes to singleton dependencies are separate work.

## Decisions

Create an async DI scope inside the retry loop. Build the pipeline from that provider and use it for retry scheduling and audit so all runtime lookups agree. Keep constructor dependencies shared. A Functions invocation scope would span immediate retries and would be unavailable to direct callers.

Await disposal on every exit, outside pipeline recoverability, so a disposal failure cannot repeat committed work.

Report the attempt outcome only after the scope closes. If cleanup alone fails, record a failed attempt and preserve the separate audit and settlement results. When cleanup fails during exception propagation, log a separate warning and let the primary exception continue unchanged.

## Risks / Trade-offs

Rebuilding behaviors adds allocations per attempt but avoids mutable singleton state. Direct callers must supply a provider supporting IServiceScopeFactory. Cleanup can fail after settlement and propagate to the host.
