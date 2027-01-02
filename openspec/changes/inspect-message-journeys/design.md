# Design

## Context

The local SQL timeline gives current state. Tooling Core already traverses structured diagnostics offline. Showcase owns the recovery journal and business counts.

## Goals / Non-Goals

Reuse these read models. Leave writes, shared endpoint authorization and worker logging alone.

## Decisions

Use a file picker within the submitted timeline. Mark CLI exports containing identifiers explicitly to prevent accidental joins on aliases. Match IDs exactly. Render events and SQL as separate observations because rows can overlap. Export a small selected-order snapshot from the presenter with timed attempts and untimed journal state. Keep file contents in component memory and reset on lookup.

## Risks / Trade-offs

The operator selects trusted exports from one environment and window. IDs can collide and clocks can disagree. Flag uncertain links, keep raw log content out of the view and bound parsing and rendering.
