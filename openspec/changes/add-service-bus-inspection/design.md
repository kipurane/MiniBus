# Design

## Context

The standalone CLI currently requires a SQL connection string before it routes any command. The CLI already supports tables and JSON, and `MiniBus.Tooling.Core` defines the read models shared by tooling front ends. The sample emulator exposes separate AMQP and management ports in both Compose and Aspire. The live integration suite already creates isolated broker entities and exercises dead-letter handling.

## Goals / Non-Goals

- Keep the broker reader reusable and the SDK dependency inside its provider project.
- Compose only the provider needed by the requested command.
- Keep the browser, timeline assembly, runtime transport, and sample topology outside this change.

## Decisions

### Use shared read models and a dedicated provider

Add a broker reader contract to `MiniBus.Tooling.Core` and implement it in `MiniBus.Tooling.AzureServiceBus` using the same Azure SDK version as the runtime transport. Return entity summaries and DLQ metadata, with nullable counts so a broker-reported zero survives mapping. Reuse the CLI's table and JSON conventions.

Putting SDK calls directly in the CLI would reduce the initial project count and couple broker behavior to one front end.

### Route CLI commands by provider

Use these command forms, with the usual `--format json` option:

| Command | Purpose |
| --- | --- |
| `minibus broker queues` | List queues and available counts |
| `minibus broker topics` | List topics |
| `minibus broker subscriptions --topic <name>` | List a topic's subscriptions and available counts |
| `minibus broker dlq peek --queue <name> [--limit <n>]` | Peek a queue DLQ |
| `minibus broker dlq peek --topic <name> --subscription <name> [--limit <n>]` | Peek a subscription DLQ |

Validate broker arguments before client creation. Read the connection strings from `MINIBUS_TOOLING_SERVICEBUS_MANAGEMENT_CONNECTION_STRING` for listing and `MINIBUS_TOOLING_SERVICEBUS_CONNECTION_STRING` for peek. Each command requires only its own setting. For emulator runs, configure the management and AMQP endpoints explicitly. For Azure SAS, document the namespace Manage access needed by the inventory commands and Listen access for the target peek. The provider can accept SDK clients supplied by its host. A single shared CLI credential would be simpler to configure and would tie peek to the management configuration in emulator use.

### Read counts from broker runtime properties and use a DLQ-scoped peek

Use the administration client's queue and subscription runtime-property enumeration for counts and topic property enumeration for topic names. Where the broker explicitly lacks a runtime-properties operation, use entity property enumeration and return unavailable counts. Authentication, connectivity, and missing-entity failures surface as sanitized diagnostics. The CLI renders unavailable counts explicitly in tables and as null in JSON. Scanning active messages would add broker requests and would produce counts with different semantics.

Use a receiver scoped to `SubQueue.DeadLetter` and a single bounded `PeekMessagesAsync` call per request. Dispose receivers and clients owned by the CLI and pass through cancellation. Map the selected metadata before rendering. Returning the SDK object or performing a receive would expose more data or introduce settlement behavior.

## Risks / Trade-offs

- **Emulator capability differences** → Verify inventory, runtime counts, and queue and subscription peek against the sample emulator. Document the operations it supports and use the existing opt-in live suite to verify Azure behavior.
- **Authenticated operations can fail independently** → Report denied access, an unavailable operation, a missing target, and connectivity errors with sanitized diagnostics. Preserve successful empty results.
- **Broker state changes between reads** → Treat counts and peek results as snapshots. Keep them separate from SQL timeline events.

## Migration Plan

Installing or updating the CLI makes the broker commands available. Operators opt in by configuring the applicable environment variables. The change requires no SQL schema, broker topology, or runtime deployment migration.

## References

- [Azure Service Bus message browsing](https://learn.microsoft.com/en-us/azure/service-bus-messaging/message-browsing)
- [Azure Service Bus dead-letter queues](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-dead-letter-queues)
- [Azure Service Bus SAS access rights](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-sas)
- [Azure Service Bus emulator configuration](https://learn.microsoft.com/en-us/azure/service-bus-messaging/test-locally-with-service-bus-emulator)
