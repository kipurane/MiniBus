# Design

## Context

The Python entry point delegates integration setup and template checks to Bash. Isolated tests and Aspire own long-lived subprocesses.

## Goals / Non-Goals

Keep shared selection, reporting, license gates and existing Unix commands. Docker Desktop service validation and a fresh checkout guide are separate follow-ups.

## Decisions

Use the active interpreter for child scripts and argument arrays for paths. Share setup across the shell and Python entry points. Use Docker by default on Windows, retain Podman discovery on Unix. Keep teardown in the process owning each stack and separate platform-specific process handling from service orchestration.

## Risks / Trade-offs

Windows console interrupts differ from POSIX termination. Exercise real descendant cleanup with an unrelated process alive. Keep shell compatibility tests on Unix. Windows CI can cover runner behavior without accepting licenses or starting containers.
