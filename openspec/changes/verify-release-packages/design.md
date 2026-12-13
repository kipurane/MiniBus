# Design

## Context

The web project tracks built assets. Running Vite just before the final Pack target can leave earlier NuGet targets reading old files. Existing template verification repacks a subset.

## Goals / Non-Goals

Exercise actual archives on a clean checkout and after edits. Keep ordinary builds independent of Node. Publishing packages and running the Functions host are out of scope.

## Decisions

- Copy tracked working files into a temporary directory. Change the HTML title there to distinguish fresh output from tracked assets on both passes.
- Run npm ci on every default pack and publish. Cache npm downloads by lockfile in CI. This avoids trusting timestamps or an existing dependency directory.
- Isolate consumer caches and use the exact solution archives for the tool and template. Share the generated project check with standalone template verification.

- Restrict SDK roll-forward to the configured feature bands within .NET 10 in the disposable copy. Check the active Node major before building. Keep the developer checkout and other jobs independent.
- Exercise the archive validator on corrupted copies and run a failing web pack last so a deliberately inconsistent manifest cannot affect positive checks.

## Risks / Trade-offs

Locked reinstalls cost time. Report elapsed wall time including restore for both passes. Network and SDK caches affect timings, so avoid fixed performance thresholds.
