# Design

## Context

Queue metadata already provides RequiresSession. The [Azure SDK](https://github.com/Azure/azure-sdk-for-net/blob/main/sdk/servicebus/Azure.Messaging.ServiceBus/README.md#dead-letter-a-message) uses an ordinary DLQ receiver even for session queues.

## Goals / Non-Goals

Support keyed recovery through the existing host action. No session state management, bulk replay or new permissions.

## Decisions

Retain PeekLock and preview matching. Validate the locked broker key using the Core rule before constructing a replay for a required destination. Preserve optional keys and existing recovery IDs so prior journal records still gate retries. Keep the exclusive journal through settlement.

## Risks / Trade-offs

Replay joins current traffic. Session ownership cannot restore historical order. All actors need the same durable journal and reliable exclusive file locks.
