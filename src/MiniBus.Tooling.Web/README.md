# MiniBus.Tooling.Web

Read-only browser tooling for local MiniBus operational troubleshooting.

`MiniBus.Tooling.Web` packages an ASP.NET Core Minimal API and a React/TypeScript UI in one web app. The first slice is intentionally read-only: it lists inbox, outbox, and saga records, shows record details, and renders best-effort message or correlation timelines from configured tooling providers.

Switching lists clears the rows and selected detail immediately. Inbox rows distinguish endpoints even when the message ID is the same. The timeline follows the latest submitted correlation ID independently of list navigation. Submitting a new search clears the previous result.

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

## API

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
