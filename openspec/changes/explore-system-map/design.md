## Context

The local catalog GET already groups replicas and retains distinct variants. Activity can be unavailable.

## Goals / Non-Goals

Trace possible paths offline. Exclude runtime observations, shared access, mutations and endpoint detail pages.

## Decisions

Use a separate catalog mode so directory filters cannot hide consumers. Index inputs by exact environment, identity, destination and compatible input kind. Schedules may target queues or topics. Show the union across variants with conflict warnings. Group branches visually and flatten the same data into a keyboard list. Use native buttons and disclosures instead of a canvas to support focus and text wrapping.

## Risks / Trade-offs

Matching declarations cannot prove delivery or distinguish namespaces within one environment. Label the source and uncertainty. Keep isolated endpoints selectable.
