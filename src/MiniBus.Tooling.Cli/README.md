# MiniBus.Tooling.Cli

Command-line tooling for local MiniBus troubleshooting.

Supply SQL credentials through the process environment variable MINIBUS_TOOLING_SQL_CONNECTION_STRING from a secret manager. Prefer integrated authentication. The CLI rejects the old connection-string option.

Read-only commands list SQL inbox, outbox, and saga records or show a best-effort SQL timeline for a message id or correlation id. The CLI supports compact table output by default and JSON output for scripts.

Bounded outbox drain is modeled as an explicit action and requires a host-provided `SqlMiniBusOutboxDispatcher` with transport dispatch dependencies. The standalone CLI command reports that drain is unsupported unless those dependencies are supplied.

## Azure Service Bus inspection

Set the environment variable for the command you run. Broker commands work independently of SQL configuration.

| Commands | Environment variable | Azure SAS access |
| --- | --- | --- |
| Queue, topic, and subscription listing | `MINIBUS_TOOLING_SERVICEBUS_MANAGEMENT_CONNECTION_STRING` | Namespace Manage |
| Dead-letter queue (DLQ) peek | `MINIBUS_TOOLING_SERVICEBUS_CONNECTION_STRING` | Listen on the target queue or topic |

For the local Billing sample emulator, use its management connection string with port `5300` for inventory and its AMQP connection string with port `5672` (or the default AMQP port) for peek. [Microsoft emulator configuration](https://learn.microsoft.com/en-us/azure/service-bus-messaging/test-locally-with-service-bus-emulator)

```bash
minibus broker queues
minibus broker topics
minibus broker subscriptions --topic domain-events
minibus broker dlq peek --queue billing-queue --limit 10
minibus broker dlq peek --topic domain-events --subscription billing --format json
```

The local Billing emulator was verified to enumerate all three entity types, and peek queue and subscription DLQs. Broker counts are snapshots. The local emulator can omit individual active and dead-letter counts even when it supplies a total. A reported zero displays as `0`. For each omitted or unsupported count, the CLI displays `Unavailable` in tables and `null` in JSON. Successful empty queries display `No results.` or `[]`.

Peek returns up to 20 messages by default and accepts limits from 1 to 100. It shows message ID, correlation ID, enqueue time, sequence number, and MiniBus message identity when available. If broker correlation is blank, peek uses `MiniBus.CorrelationId`. For identity it checks `MiniBus.MessageType`, the broker subject, then the first nonempty semicolon-separated entry in `MiniBus.EnclosedMessageTypes`.

Peek leaves messages in the DLQ and omits payloads, application properties outside the selected metadata, claim-check references, and free-form dead-letter diagnostics.

## Inspect outbox recovery

Apply SQL schema scripts through 005. Use `minibus outbox list --status RetryDue` or `minibus outbox list --message-id ID --format json`. Filters accept Pending, Claimed, RetryScheduled, RetryDue, ExpiredClaim, Quarantined, Dispatched and Failed (legacy errors without recovery timestamps). JSON keeps numeric `status` and adds `statusName`. The retry timestamp is separate from scheduled message delivery.

Set `MINIBUS_TOOLING_OUTBOX_CLAIM_LEASE_SECONDS` to the dispatcher's positive lease in seconds rounded up. Omit it for unknown or mixed leases. Claimed rows then show unknown expiry (null `claimExpired` in JSON), and filtering by ExpiredClaim reports an unsupported query.

## Operational health

Run `minibus health --format json` (optionally with `--schema MiniBus`). The command always emits JSON. Exit 0 means the snapshot was produced. Check each source and its `observedUtc` before using the counts. With no settings the result is `{"sql":null,"broker":null,"processing":null}`. A null source means unavailable, including failed reads. A null count means unknown. Zero is a measurement.

- `MINIBUS_TOOLING_SQL_CONNECTION_STRING` reads the outbox and sagas through schema 005. Each exact endpoint has a retained last dispatch time (null if none remains) and an undispatched backlog excluding quarantine. Retries include all backlog rows with a next attempt time, including claimed or due retries. Quarantine is counted separately. Incomplete sagas idle for 24 hours or more count as overdue across the schema. This threshold is an investigation aid. Check business deadlines separately.
- `MINIBUS_TOOLING_SERVICEBUS_MANAGEMENT_CONNECTION_STRING` reads queues and all topic subscriptions using the management access above. Match physical destinations to endpoint names using your deployment configuration. A failed inventory read makes the entire broker observation unavailable.
- `MINIBUS_TOOLING_PROCESSING_FILE` points to an optional host-generated local JSON file. The inbox records successful processing only. Export observed failures and processing retries from your own telemetry over a consistent window, for example the last five minutes. Include one affected message ID for each positive count. An example file follows.

```json
{
  "observedUtc": "2026-01-02T03:04:05Z",
  "endpoints": [
    { "endpointName": "Billing", "failures": 2, "failedMessageId": "invoice-17", "retries": 0 },
    { "endpointName": "Inventory", "failures": null, "retries": 1, "retryMessageId": "stock-3" }
  ]
}
```

Use a trusted, access-controlled path and replace the file atomically. Include only safe endpoint names and IDs. Missing counts remain unknown. Invalid JSON, duplicate endpoints, negative counts, missing required samples or missing or future observation times make processing unavailable. Old observations retain their original timestamp. Compare it to your export interval to detect stale data.

Each invocation scans retained SQL history and enumerates broker inventory. Times for those reads mark the beginning of each observation. The providers can change independently. Compare successive snapshots to assess progress and tune polling to your deployment size.
