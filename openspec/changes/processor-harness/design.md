## Context
MiniBus.Testing depends only on Core. Functions resolves the dispatcher and retry scheduler through DI.

## Goals / Non-Goals
Run ordered deliveries without external services. Leave concurrency, broker locks and durable storage to integration tests.

## Decisions
Use a separate MiniBus.AzureFunctions.Testing package. Build one provider per scenario and dispose it asynchronously. Use production message mapping and routes, recording IAzureServiceBusSender and IMiniBusMessageActions calls. Let tests select the next envelope explicitly so they can interleave events and timeouts. Use a per-processor clock for relative deadlines, preserving system defaults.

## Risks / Trade-offs
Redelivery alone cannot guarantee deduplication. Use an opt-in in-memory inbox for committed IDs. Direct sends can survive failed handling. Avoid suggesting SQL atomicity or automatic timer execution.
