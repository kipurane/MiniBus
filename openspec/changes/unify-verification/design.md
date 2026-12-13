# Design

## Context

The integration shell sets local endpoints and owns runtime discovery. The Python runners own probes, required fixture checks, report publication and cleanup.

## Goals / Non-Goals

Share mode selection and test commands across workstations and CI. Keep manual live testing, license decisions and workflow scheduling separate.

## Decisions

Use Python argparse and serial subprocesses to support CI subsets without duplicating orchestration in YAML. Full pairs filtered quick tests with focused isolated integration to avoid repeating unit tests or competing with shared consumers. CI retains shared integration and its always-run teardown. Preserve single report paths and suffix multi-stage reports by stage to avoid replacement. Forward termination so isolated runners can finish cleanup.

## Risks / Trade-offs

Full stops on the first failure. Independent jobs continue to surface unrelated failures. Keep the offline broker assertion specific to clean workers because developer ports can be occupied.
