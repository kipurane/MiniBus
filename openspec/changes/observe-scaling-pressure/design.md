# Design

## Context

An outbox can drain into an overloaded queue. Billing's incoming messages and outgoing operations have different cardinalities.

## Goals / Non-Goals

Identify sustained pressure on one queue and correlate resource symptoms. Leave admission control to operators. Preserve the existing sampler, runtime and alert set.

## Decisions

Use a separate opt-in Prometheus group. Compare like-for-like rates and require rising active depth to damp transient differences. Keep independent diagnostic signals on a shared Grafana timeline so missing SQL metrics cannot mask a broker outage. Use deterministic rule tests to control demand and observe recovery.

## Risks / Trade-offs

A flat but stuck queue needs separate monitoring. Counter resets and export gaps can distort short windows. Require a single aggregate feed per queue with fresh observations and document the sampling contract.
