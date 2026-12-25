# Design

## Context

SQL stores saga metadata. Timeout intent, rolled back conflicts and missing-instance decisions cannot reliably be reconstructed from current rows.

## Goals / Non-Goals

Investigate one correlation in the CLI without modifying processing, adding schema or changing the dashboard threshold.

## Decisions

Use existing saga and timeline readers with a fixed limit each. Compare elapsed times in Tooling Core at one instant. Recheck exact correlation after SQL collation matching. Read a bounded local JSON file containing type limits and optional typed observations. Keep history separate from current rows because correlations can outlive an instance. Alias message IDs by default.

## Risks / Trade-offs

Reads are independent and history may be incomplete. Surface truncation and unavailable sources. Operators must scope observations to one environment and review stage codes for disclosure. Repeat the command to confirm recovery.
