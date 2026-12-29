# Design

## Context

Billing uses two hosts with shared SQL. HostedDelivery validates a dedicated queue and database and parses connection strings.

## Goals / Non-Goals

Supply infrastructure and operator checks. Keep code publication, schema ownership and actual measurements separate.

## Decisions

Use Flex with separate host accounts and system identities. Scope Billing permissions by entity. Resolve benchmark keys inside Azure for the existing client. Use Entra SQL and explicit firewall configuration. Require a dedicated group per deployment and refuse removal on unexpected inventory.

## Risks / Trade-offs

Role propagation can delay startup. Cost reporting lags, so operators must supervise a deadline. Group removal requires exclusive control during cleanup.
