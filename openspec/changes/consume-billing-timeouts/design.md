# Design

## Context

The saga already correlates by invoice ID. The transport uses the scheduled destination for non-event retries.

## Goals / Non-Goals

Close the receive path without changing saga policy, production timing or the hosted benchmark.

## Decisions

Use generated bindings and endpoint validation alongside existing inputs. Give the worker the same entity-level role as the command trigger for scaling and retry sends. Keep dispatcher grants separate. Shorten one persisted due time in a private test schema after asserting the default, avoiding a production test switch.

## Risks / Trade-offs

Old queued deadlines can arrive immediately on deployment. Check the backlog and shared state first. Emulator checks cannot prove Azure role propagation.
