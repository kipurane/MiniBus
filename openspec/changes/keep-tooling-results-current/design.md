# Design

## Context

The client shares one error across independent reads. Its callbacks can overwrite newer state.

## Goals / Non-Goals

Preserve the latest list and submitted timeline independently. Leave transport, storage and broker inspection unchanged.

## Decisions

Give list state a React lifetime keyed by view so changing views drops the selection synchronously. Track each timeline submit by request identity because query strings can repeat. Encode inbox keys as JSON pairs to avoid delimiter collisions.

## Risks / Trade-offs

Ignored requests can still finish on the server. Controlled fetch promises in DOM tests exercise reordered completions without relying on network timing.
