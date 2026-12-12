# Design

## Context

Functions registers one route table per endpoint. Service Bus sends to queues or topics. A subscription cannot receive a direct send. The existing inbox key prefers the original ID, then MiniBus message ID, then the broker ID.

## Goals / Non-Goals

Preserve that key and keep scheduling ahead of settlement. Leave immediate retries, ordinary outgoing routes, SQL schemas, queue provisioning and broker settlement ownership unchanged.

## Decisions

- Add a retry queue mapping to the endpoint's route table. An endpoint can reuse its input trigger. Reject a missing event mapping and a known publish topic. Reordering ordinary schedule routes would also redirect business events.
- Use the destination queue as the endpoint boundary. Hash a length-delimited tuple of destination, original ID and attempt number with SHA-256. Random IDs would defeat duplicate detection after an ambiguous acknowledgement. Appending a suffix to the original can exceed the broker limit.
- Set both transport and MiniBus message IDs on a copied envelope. Use the same logical ID for the first recovery decision and persistence. Preserve existing nonblank original IDs, including legacy retries. Standalone scheduling without a counter represents attempt one.

## Risks / Trade-offs

- A queue name cannot prove ownership. Applications must configure and consume endpoint-local queues. Broker duplicate detection has a finite window, so keep inbox protection and idempotent handlers.
- Scheduling, audit and completion remain independent. A failed operation can still cause broker redelivery.

## Migration Plan

Deploy queue consumers and add event retry routes before enabling the updated scheduler. Drain retry queues before removing a consumer on rollback. Older schedulers can still republish events or lose retries inside the duplicate detection window.
