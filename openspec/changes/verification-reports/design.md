# Design

## Context

The shell checks runtime availability before Python starts. Integration deletes TRX after verification. Both isolated runners may suppress a secondary teardown exception.

## Goals / Non-Goals

Support opt-in reporting on existing commands. Leave orchestration, hosted publication, manual live checks and selection unchanged.

## Decisions

Use MINIBUS_VERIFICATION_REPORT for one destination per invocation. Write atomically on exit, including shell prerequisite failures when Python is available. Use a shared Python recorder with monotonic command timing and TRX case durations. Group required tests by fixture and remaining solution tests by live category or project. Count non-test stages as checks. Record cleanup at its ownership boundary before exception suppression. Allow only controlled diagnostics.

## Risks / Trade-offs

Forced termination cannot guarantee publication. Summed case durations can overlap. A failed write must fail an otherwise successful run and preserve a primary error.
