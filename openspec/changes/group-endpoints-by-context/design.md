## Context

The local catalog groups replicas using exact environment and endpoint names. Workers and shared authorization have no dependency on business metadata.

## Goals / Non-Goals

Allow offline ownership annotation and browsing. Search, health and shared discovery remain separate backlog items.

## Decisions

Keep the original version 1 exporter. A second overload writes version 2 with a separate metadata array keyed by environment and endpoint. This avoids changing worker registrations or replica comparison. Validate annotations with the catalog label policy. Group in React after one local API read so switching views preserves the snapshot.

## Risks / Trade-offs

Upgrade readers before distributing version 2. Operators must supply public labels only. Reject stale or ambiguous targets to prevent silent misattribution.
