# Design

## Context
Shared hosts bind operational records to one endpoint. A local file may include every endpoint and untrusted cross-references.

## Goals / Non-Goals
Allow authorized topology discovery. Keep operational access and local inspection unchanged.

## Decisions
Require the host endpoint grant for the session. Intersect configured catalog sources with exact roles on the same identity. Audit all selected endpoints before opening any single-endpoint export. Reject mixed files. Return a minimal graph of endpoint names and directed operations joined by contract, destination and compatible entity kind. Omit raw addresses, free text, unmatched routes and ambiguous schedules. Use the existing catalog bookmarks with a restricted shared directory and dependency list.

## Risks / Trade-offs
Operators maintain separate exports. Missing authorized exports fail the request. Hidden sources cannot affect the graph. Removing the source list restores default denial.
