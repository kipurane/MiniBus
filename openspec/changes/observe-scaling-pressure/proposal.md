# Proposal

## Why

A growing outbox alone cannot tell operators whether downstream consumers keep pace or when to reduce load.

## What Changes

- Add Prometheus rules and a Grafana view linking dispatcher health, throughput and resource pressure.
- Replay an outage and reduced producer load through the rules and document recovery checks.

## Capabilities

### Modified Capabilities

- `processing-metrics` gains operational examples for detecting saturation.

## Impact

Optional monitoring assets require host and broker exports. Delivery semantics and MiniBus meters remain unchanged.
