# Design

## Context

The AppHost SDK chooses a platform-specific Dashboard at restore time.

## Goals / Non-Goals

Clear the advisory on macOS ARM64 while preserving the local topology and explicit license gate. Leave container versions and runtime dependencies alone.

## Decisions

Use 13.6.5, the first patched release, for both direct references. Check alignment in the existing sample acceptance suite. Verify the actual transitive resolution separately on macOS because the test project can run independently of an AppHost restore.

## Risks / Trade-offs

A successful build can miss startup regressions. Check the Dashboard and orchestration with local services when authorized. Never interrupt an existing stack or accept licenses without consent.
