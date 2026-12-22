# Design

## Context

SQL endpoint comparisons can use case-insensitive collations. Sagas lack endpoint ownership and health and timelines combine sources.

## Goals / Non-Goals

Support least-privilege shared inspection. Keep recovery and cross-endpoint dashboards outside this change.

## Decisions

Use one endpoint per host with exact role values, server-side query injection and ordinal response checks. Allow only annotated routes. Bind the broker destination separately because entity names can differ from logical endpoints. Require a host audit writer before reads. Keep direct local use explicit and separate.

## Risks / Trade-offs

Deployments must map destinations correctly and use separate app registrations across environments. Existing hosts must migrate roles. Denying unscoped views sacrifices some diagnostics to prevent disclosure.
