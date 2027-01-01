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
| Dead-letter queue (DLQ) peek and group | `MINIBUS_TOOLING_SERVICEBUS_CONNECTION_STRING` | Listen on the target queue or topic |

For the local Billing sample emulator, use its management connection string with port `5300` for inventory and its AMQP connection string with port `5672` (or the default AMQP port) for peek. [Microsoft emulator configuration](https://learn.microsoft.com/en-us/azure/service-bus-messaging/test-locally-with-service-bus-emulator)

```bash
minibus broker queues
minibus broker topics
minibus broker subscriptions --topic domain-events
minibus broker dlq peek --queue billing-queue --limit 10
minibus broker dlq peek --topic domain-events --subscription billing --format json
```

The local Billing emulator was verified to enumerate all three entity types, and peek queue and subscription DLQs. Broker counts are snapshots. The local emulator can omit individual active and dead-letter counts even when it supplies a total. A reported zero displays as `0`. For each omitted or unsupported count, the CLI displays `Unavailable` in tables and `null` in JSON. Successful empty inventory and peek queries display `No results.` or `[]`.

Peek returns up to 20 messages by default and accepts limits from 1 to 100. It shows message ID, correlation ID, enqueue time, sequence number, and MiniBus message identity when available. If broker correlation is blank, peek uses `MiniBus.CorrelationId`. For identity it checks `MiniBus.MessageType`, the broker subject, then the first nonempty semicolon-separated entry in `MiniBus.EnclosedMessageTypes`.

Peek leaves messages in the DLQ and omits payloads, application properties outside the selected metadata, claim-check references, and free-form dead-letter diagnostics.

### Troubleshoot dead letters

```sh
minibus broker dlq group --queue billing-queue --limit 50
minibus broker dlq group --topic domain-events --subscription billing --trace-base https://traces.example/trace/ --format json
```

Group uses the same Listen setting, identity fallback and limits as peek. One endpoint means one queue or one subscription under its topic. Each report records when the peek finished. Even a short or empty sample has an unknown total. Use inventory separately for available broker counts.

Start with the largest group. The UTC range and hourly buckets describe original enqueue times in the sample. Messages without enqueue timestamps count toward the group total and appear separately under `Missing enqueue times` when present. JSON always includes `missingEnqueueCount`. These buckets cannot establish when failures occurred or how fast the DLQ is growing. The delivery range includes only known counts. Up to three sequence numbers per group favor traced messages, then recent enqueues. The first valid W3C parent supplies the trace ID. The reader checks `Diagnostic-Id` first and falls back to `traceparent` when it is missing or malformed. The optional HTTPS viewer base appends that ID locally. Keep credentials, queries and fragments out of the URL.

- For `PermanentFailure`, check deployed contracts, serialization and claim-check access.
- For `RetriesExhausted`, `ProcessingFailed` or `MaxDeliveryCountExceeded`, inspect dependency outages, handler traces and lock expiry. Check for prior side effects before considering recovery.
- For `Expired`, compare TTL with consumer downtime. For size or hop failures inspect headers and forwarding routes.
- `Other` hides unrecognized reasons. `Unknown` indicates missing evidence. Use authorized logs for details. Keep report access restricted because message identities, endpoint names and trace IDs remain visible.

## Inspect outbox recovery

Apply SQL schema scripts through 006. Use `minibus outbox list --status RetryDue` or `minibus outbox list --message-id ID --format json`. Filters accept Pending, Claimed, RetryScheduled, RetryDue, ExpiredClaim, Quarantined, Dispatched and Failed (legacy errors without recovery timestamps). JSON keeps numeric `status` and adds `statusName`. The retry timestamp is separate from scheduled message delivery.

Set `MINIBUS_TOOLING_OUTBOX_CLAIM_LEASE_SECONDS` to the dispatcher's positive lease in seconds rounded up. Omit it for unknown or mixed leases. Claimed rows then show unknown expiry (null `claimExpired` in JSON), and filtering by ExpiredClaim reports an unsupported query.

## Operational health

Run `minibus health --format json` (optionally with `--schema MiniBus`). The command always emits JSON. Exit 0 means the snapshot was produced. Check each source and its `observedUtc` before using the counts. With no settings the result is `{"sql":null,"broker":null,"processing":null}`. A null source means unavailable, including failed reads. A null count means unknown. Zero is a measurement.

Check `processing.isStale` before treating a zero as evidence of current health. Like `doctor`, the command flags observations older than five minutes using `observedUtc`. A stalled exporter can leave historical counts and message IDs in the file. If the file disappears or fails validation, `processing` becomes null. Restore the exporter and rerun the command to confirm a new timestamp and `isStale: false`, even if SQL is unavailable.

- `MINIBUS_TOOLING_SQL_CONNECTION_STRING` reads the outbox and sagas through schema 006. Each exact endpoint has a retained last dispatch time (null if none remains) and an undispatched backlog excluding quarantine. Retries include all backlog rows with a next attempt time, including claimed or due retries. Quarantine is counted separately. Incomplete sagas idle for 24 hours or more count as overdue across the schema. This threshold is an investigation aid. Check business deadlines separately.
- `MINIBUS_TOOLING_SERVICEBUS_MANAGEMENT_CONNECTION_STRING` samples queues and topic subscriptions using the management access above. Match physical destinations to endpoint names using your deployment configuration. A failed inventory read makes the entire broker observation unavailable.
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

### Export from the local sample workers

Create a fresh private directory and pass the same absolute path to the Billing and Inventory Functions processes. Use one worker process per endpoint on one machine. For example, set these variables before starting the workers and tools from the same shell.

```sh
export MINIBUS_SAMPLE_PROCESSING_DIRECTORY="$(mktemp -d)"
export MINIBUS_TOOLING_PROCESSING_FILE="$MINIBUS_SAMPLE_PROCESSING_DIRECTORY/processing.json"
export MiniBus__Tooling__ProcessingFile="$MINIBUS_TOOLING_PROCESSING_FILE"
```

[The sample exporter](https://github.com/kipurane/MiniBus/blob/main/samples/SampleProcessingHealth.cs) runs only when the directory is configured. Inventory replaces `inventory.json` on startup and every 30 seconds. Billing reads it on its own 30-second tick and atomically replaces `processing.json` with both rows. Allow a minute for both workers to report. Use `inventory.json` directly for Inventory alone. Keep the directory writable and private, and remove it after stopping both workers.

Each row counts structured `MiniBus.Processing` outcomes since that process started. Restarts reset its totals. Zero means no matching outcomes observed. Each immediate or scheduled delayed retry adds one retry. Each propagated failure or dead letter adds one failure. These count events, so the same message can contribute to both totals. The exporter keeps the latest matching sample GUID, SQL outbox ID or retry ID. Use synthetic data only. If no such ID exists for a positive total, the count stays unknown until a safe example arrives. A missing or unreadable Inventory file leaves both Inventory counts unknown. A single invalid count or unsafe example leaves the other measurement available.

Run `minibus health --format json`, check the telemetry row in `minibus doctor` with your deployment manifest, and refresh Health in the dashboard. Doctor checks coverage even when counts are positive. Other checks need their own settings. The combined timestamp uses the older observation. Stop either worker for over five minutes to see stale evidence and a failed telemetry check. Restart and refresh after both ticks to verify recovery. Failed writes leave the previous file in place and retry on the next tick. This example does not aggregate multiple replicas or retain counts across restarts.

## Deployment doctor

Run `minibus doctor` or `minibus doctor --format json --schema MiniBus` before enabling traffic. The command only reads metadata, pending endpoint names and local files. It never creates containers, receives messages, starts dispatchers or changes grants. Exit 0 means all requested checks passed. Exit 1 means a failure or invalid usage. Exit 2 means a warning or incomplete evidence without a confirmed failure. A `warning` means a protection layer is known to be disabled. Each JSON row contains `check`, `status` and `detail`. A `blocked` check indicates denied access. An `unavailable` check lacks a prerequisite or provider support.

Set `MINIBUS_TOOLING_DEPLOYMENT_FILE` to a trusted local JSON export from the deployed host configuration and intended routing plan. Refresh it on every rollout. Include all fields, keep credentials out of the file and supply connection settings through the environment. For example, a deployment with one logical dispatcher and a filtered subscription could use

```json
{
  "endpoints": ["Billing"],
  "inboxEnabled": { "Billing": true },
  "dispatchers": { "billing-worker": ["Billing"] },
  "maxAttempts": 10,
  "initialRetrySeconds": 30,
  "replaySeconds": 86400,
  "scheduleSeconds": 3600,
  "inboxRetentionSeconds": 172800,
  "failedOutboxRetentionSeconds": null,
  "payloadRetentionSeconds": 172800,
  "claimCheckContainer": "minibus-payloads",
  "queues": ["billing-queue"],
  "subscriptions": [
    { "topic": "domain-events", "name": "billing", "sqlRules": { "paid": "paid = 1" } }
  ]
}
```

- Set `inboxEnabled` by exact endpoint name from the effective host configuration. A retained logical message ID suppresses repeat processing only at that endpoint. A disabled inbox can let handlers run again. A missing map, missing entry or null value means unknown. A passing retention check alone says nothing about inbox use.
- Set `replaySeconds` to the longest interval from first processing through the last retry and manual recovery. For example, allow 86400 seconds for six hours of retries followed by eighteen hours for operator recovery. Use the shortest effective inbox retention across these endpoints. Short retention fails. Missing retention or replay evidence is unavailable. Older manifests without inbox declarations now yield exit 2 unless another check fails. Remove `inboxEnabled` before using older CLI versions.
- Check `queues[i].duplicateDetection` and `subscriptions[i].topic.duplicateDetection`. Service Bus filters repeated sends with the same broker deduplication key during the reported history window. Delivery can still repeat after lock loss. A new transport ID can bypass that filter. If metadata is unavailable, inspect the broker or resource row for the cause. Neither layer protects external charges on its own. Use a stable business key and reconcile ambiguous results before replay.
- List every session-enabled queue in both `queues` and `sessionQueues`, including retry and timeout queues. Set `"requiresSession": true` on each session-enabled subscription. Omitted settings mean ordinary listeners. Doctor checks each entity against its declared mode.
- List every SQL outbox endpoint exactly once across logical dispatcher groups. Combine replicas of the same worker. Doctor checks assignments, not worker liveness. Compare the [health report](#operational-health) for dispatch progress.
- Use effective whole seconds. Doctor flags any failed-outbox threshold because it cannot verify that every cleanup job has upgraded to preview-only failure retention. Payload retention must cover maximum scheduled delay, the sum of SQL retry delays (doubling up to 64 times the initial delay) and replay. Add margin for outages and processing time. Use `null` for the container and 0 for payload retention when claim-check is off.
- `MINIBUS_TOOLING_SQL_CONNECTION_STRING` needs schema or database VIEW DEFINITION and SELECT on Inbox, Outbox and Sagas. Doctor checks column names through script 006, enabled unfiltered key sequences and uniqueness. It does not compare types, included columns or defaults. It counts undeclared endpoints with undispatched rows including quarantine. This can scan the outbox.
- `MINIBUS_TOOLING_SERVICEBUS_MANAGEMENT_CONNECTION_STRING` uses the management access above. Declare at least one queue or subscription. Doctor checks active entities and exact named SQL expressions, including unexpected default rules. Array positions start at zero. Correlation filters are unsupported and fail comparison. Rule actions and unrelated entities are outside the comparison.
- `MINIBUS_TOOLING_STORAGE_CONNECTION_STRING` needs permission to read claim-check container properties when enabled. This verifies the diagnostic identity's metadata access only. Verify application send, receive and payload read/write rights separately.
- `MINIBUS_TOOLING_PROCESSING_FILE` uses the [health export](#operational-health). Include failure and retry counts for each endpoint observed within five minutes. A positive count is valid evidence of telemetry. Investigate it separately.

Without a usable deployment file, SQL catalog checks can still run. The report remains incomplete and omits checks dependent on the file.

## Bounded searches

Use `minibus outbox list --message-type Contracts.CreateInvoice --limit 25`. Repeat a list command with the same filters and `--cursor TOKEN` from standard error to continue. Lists return up to 100 rows by default and accept limits through 500. Endpoint names match exactly. Cursors encode row keys and timestamps and should be treated like message IDs. JSON arrays stay on standard output. Timeline JSON reports `isTruncated`.

Broker inventory commands stop at 500 entities or 10 SDK pages per enumeration and warn on standard error when incomplete. Health examines subscriptions for up to 20 topics and returns at most 500 queues and subscriptions combined. Check `broker.isTruncated` before drawing conclusions about missing destinations.

## Correlate processing diagnostics

Use `minibus diagnostics` offline with a UTF-8 JSON Lines file from your structured log sink. For a short local capture, copy [ProcessingJsonLines.cs](https://github.com/kipurane/MiniBus/blob/main/docs/ProcessingJsonLines.cs) into each host and register `builder.Logging.AddProvider(new ProcessingJsonLines(privateFilePath))` with a separate private path per process. Enable Information for `MiniBus.Processing`. This example writes synchronously and records raw IDs. Stop capture before combining the files and remove them after investigation. The default JSON console formatter can drop structured dictionary fields. Check that your export preserves State. For example, save these lines as `processing.jsonl`.

```jsonl
{"Timestamp":"2026-01-01T10:00:00Z","Category":"MiniBus.Processing","State":{"EndpointName":"Billing","MessageId":"invoice","CorrelationId":"flow-7","ProcessingOutcome":"completed"}}
{"Timestamp":"2026-01-01T10:01:00Z","Category":"MiniBus.Processing","TraceId":"1234567890abcdef1234567890abcdef","State":{"EndpointName":"Inventory","MessageId":"reserve","CausationId":"invoice","ProcessingOutcome":"retried","RetryAttempt":"0"}}
```

```sh
minibus diagnostics --logs processing.jsonl --by message --id invoice
# Optional snapshot from a SQL-connected shell
minibus outbox list --correlation-id flow-7 --format json > outbox.json
minibus diagnostics --logs processing.jsonl --outbox outbox.json --by correlation --id flow-7 --trace-base https://traces.example/trace/
```

Choose one exact `--by` field from `message`, `causation`, `correlation`, `trace` or `saga` (SagaCorrelationId). The JSON report follows shared IDs and parent links transitively. Scope input to one environment and incident window, since reused IDs can join unrelated branches. Each file has a 4 MiB limit. Check SQL cursor warnings before relying on an export. Protect both files and shell history as sensitive.

The report aliases message, causation, correlation and saga IDs unless you pass `--include-identifiers`. Endpoint names and W3C trace IDs remain visible. TraceId can be on the record, in State or in an activity scope. The optional HTTPS base appends the trace ID locally without contacting the viewer.

Read `gaps` first. The example lacks SQL evidence and a final Inventory outcome. Missing logs, sampling, retention and clock skew can leave other gaps undetected. RetryAttempt and DelayedRetryAttempt reflect recorded headers. SQL status and claim count describe the snapshot even on creation events. Multiple claims suggest possible replay. They cannot establish how many sends reached the broker. A dispatch timestamp alone does not establish consumer success.

## Diagnose a stalled saga

Use `minibus sagas list --status Active` to find the stored data type and correlation ID. With the same read-only SQL setting, save the following as `saga.json` and substitute your exact values.

```json
{
  "expectations": [
    { "dataType": "BillingSagaData", "maxAgeMinutes": 1440, "maxIdleMinutes": 30 }
  ],
  "observations": [
    { "dataType": "BillingSagaData", "correlationId": "flow-7", "kind": "missing-saga", "timestamp": "2026-03-01T01:00:00Z", "messageId": "m1" },
    { "dataType": "BillingSagaData", "correlationId": "flow-7", "kind": "concurrency-conflict", "timestamp": "2026-03-01T01:05:00Z", "messageId": "m2" },
    { "dataType": "BillingSagaData", "correlationId": "flow-7", "kind": "summary", "timestamp": "2026-03-01T01:10:00Z", "stage": "awaiting-payment" },
    { "dataType": "BillingSagaData", "correlationId": "flow-7", "kind": "timeout-due", "timestamp": "2026-03-01T02:00:00Z", "messageId": "m3" }
  ]
}
```

```sh
minibus sagas diagnose --correlation-id flow-7 --input saga.json
```

The JSON report compares time since creation and last update with positive, whole-minute limits for each exact data type. Either limit reached makes an active saga `overdue`. Missing limits or inconsistent timestamps give `unknown`. After restoring the dependency, rerun and check for a newer update or `completed`. A missing row alone cannot confirm recovery. The health dashboard keeps its separate 24-hour idle threshold.

Have the application export optional observations for one environment and incident window. Use UTC event times, except for `timeout-due`, where the timestamp is the expected deadline. Check actual delivery separately. Supply only pre-redacted summary stage codes (1–64 ASCII letters, digits, hyphens or underscores). Stage codes, endpoints and type names are visible. Never include secrets, raw state or business values in them. Use UTF-8 JSON up to 1 MiB. Unknown fields and duplicate type limits fail validation.

Check `gaps` before drawing conclusions. The command reads up to 100 saga rows and 100 timeline fragments independently. It shows inbox and outbox messages sharing the exact correlation. History may be incomplete or span multiple instances. Observations remain visible even after row cleanup. Message aliases are local to one report. Use `--include-identifiers` for raw message IDs in a private terminal. Protect the file and shell history.
