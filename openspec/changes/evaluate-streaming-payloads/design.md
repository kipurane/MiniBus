## Context

The Blob provider already validates metadata and pins reads to an ETag. Core expects BinaryData.

## Goals / Non-Goals

Measure concurrent receive cost through JSON materialization. Exclude producer cost, broker settlement and public API changes.

## Decisions

Use separate processes per mode, the same deterministic array of short JSON values and the same Web JSON defaults. Compare the current claim-check interface and serializer with await-using OpenReadAsync and asynchronous deserialization. Sample working set after warmup to exclude startup peaks. Use a unique container per invocation and delete it in finally. Test interrupted reads separately against the storage fixture.

## Risks / Trade-offs

Sampling can miss peaks. Blob SDK buffers, GC and the materialized object graph contribute to both paths. Local emulator timings cannot predict hosted capacity.
