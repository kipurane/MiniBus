# MiniBus.Tooling.Web

Read-only browser tooling for local MiniBus operational troubleshooting.

`MiniBus.Tooling.Web` packages an ASP.NET Core Minimal API and a React/TypeScript UI in one web app. The first slice is intentionally read-only: it lists inbox, outbox, and saga records, shows record details, and renders best-effort message or correlation timelines from configured tooling providers.

Switching lists clears the rows and selected detail immediately. Inbox rows distinguish endpoints even when the message ID is the same. The timeline follows the latest submitted correlation ID independently of list navigation. Submitting a new search clears the previous result. Navigation cancels the previous list request. A new search cancels the previous timeline request. Editing the destination or limit, submitting a different correlation ID or repeating a peek cancels the previous peek.

## Configuration

The API denies anonymous requests by default. For direct local development, set `MiniBus__Tooling__AllowLocalAccess=true` and bind to loopback. This allows requests from the local machine with a localhost or loopback host and no forwarding headers. Keep this setting disabled behind a reverse proxy or on shared machines.

For shared use, embed the endpoints in an HTTPS host that authenticates users before endpoint execution and assigns the `MiniBus.Operator` role. The standalone app includes no identity provider. Configure a read-only SQL identity through a secret provider or `MiniBus__Tooling__Sql__ConnectionString`. The following example uses integrated authentication.

```json
{
  "MiniBus": {
    "Tooling": {
      "Sql": {
        "ConnectionString": "Server=sql.example;Database=MiniBus;Integrated Security=True;Encrypt=True",
        "SchemaName": "MiniBus"
      }
    }
  }
}
```

Connection strings and credentials remain application-owned. The web app does not print them in API responses or UI output.

## Dead-letter samples

Set `MiniBus__Tooling__ServiceBus__ConnectionString` on the server to enable peeks. Use a Listen credential scoped to the destinations operators may inspect. Anyone with access to the tooling API can peek there. Keep credentials out of URLs and the browser. Omitting the setting disables peeks. SQL and Service Bus can each run independently.

Submit a correlation ID with **Timeline**, select a queue or a topic and subscription, then choose **Peek**. Only exact, nonempty matches for the submitted ID are highlighted. Changing that ID resets the form. You can also peek without SQL. A peek samples up to 20 messages by default (1–100) without locking or settling them. Repeating it can show the same messages. An empty sample or missing match cannot establish delivery or rule out other dead letters. SQL history stays separate.

- `GET /api/tooling/dead-letters?queue=billing-queue&limit=20`
- `GET /api/tooling/dead-letters?topic=domain-events&subscription=inventory`

Each row contains message ID, optional correlation ID, enqueue time, sequence number (decimal text for full precision) and optional message identity. Invalid queries return 400. Missing configuration and broker failures return 503 with a sanitized explanation.

See the [packaged browser check](../../README.md#packaged-browser-check) for automated local verification.

## SQL API

The read-only API lives under `/api/tooling`:

- `GET /api/tooling/inbox`
- `GET /api/tooling/inbox/{messageId}`
- `GET /api/tooling/outbox`
- `GET /api/tooling/outbox/{messageId}`
- `GET /api/tooling/sagas`
- `GET /api/tooling/sagas/{correlationId}`
- `GET /api/tooling/timeline/message/{messageId}`
- `GET /api/tooling/timeline/correlation/{correlationId}`

Limits range from 1 to 500 with a default of 100. Outbox errors appear as a fixed code even for legacy records.

Common query parameters are `endpoint`, `messageId`, `correlationId`, `status`, `from`, `to`, and `limit` where the underlying provider supports them.

## Safety

The first web slice does not expose outbox drain, retry, DLQ resubmit, message replay, destructive broker operations, or other state-changing actions. Full message bodies, full saga data, and credentials are not shown by default.

Aspire local orchestration for the reference stack lives under `samples/MiniBus.Samples.AppHost`. Aspire is not a runtime dependency of this package.

## Inspect outbox recovery

Apply SQL schema scripts through 005. Open **Outbox**, choose a recovery state and select an operation for its attempts, retry and quarantine timestamps, claim age and failure code. The API accepts filters such as `GET /api/tooling/outbox?status=RetryDue`. JSON includes `statusName` alongside numeric `status`.

Set `MiniBus__Tooling__Sql__OutboxClaimLeaseSeconds` to the dispatcher lease rounded up to whole seconds only when it applies to all inspected rows. Otherwise leave it unset. The UI shows unknown expiry for claims and the API rejects the ExpiredClaim filter with HTTP 400. Reopen the view for a fresh snapshot.

## Operational health

Choose **Health** and use **Refresh** to take a new snapshot. The protected `GET /api/tooling/health` route returns the same observations as [minibus health](../MiniBus.Tooling.Cli/README.md#operational-health). Check each UTC timestamp. Missing sources and unknown counts display as unavailable, while measured zero stays visible.

- Configure SQL as above and apply scripts through 005. Inspect a highlighted retry or quarantine count for an example outgoing message. Overdue sagas are active records idle for at least 24 hours across the schema. The linked search uses a representative correlation ID.
- Set `MiniBus__Tooling__ServiceBus__ManagementConnectionString` on the server for queue and subscription inventory. Use a namespace management credential only in a trusted host. Selecting a dead-letter count fills in the destination. **Peek** requires the separate Listen setting under [Dead-letter samples](#dead-letter-samples).
- Set `MiniBus__Tooling__ProcessingFile` to a trusted local file using the [processing export format](../MiniBus.Tooling.Cli/README.md#operational-health). The host supplies the export. Failure and retry counts open an example message timeline. A failed attempt can have no SQL history.

Records can change or expire between observation and inspection. Refresh to see the latest counts.
