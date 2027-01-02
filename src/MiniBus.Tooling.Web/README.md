# MiniBus.Tooling.Web

Read-only browser tooling for local MiniBus operational troubleshooting.

`MiniBus.Tooling.Web` packages an ASP.NET Core Minimal API and a React/TypeScript UI in one web app. The first slice is intentionally read-only: it lists inbox, outbox, and saga records, shows record details, and renders best-effort message or correlation timelines from configured tooling providers.

Switching lists clears the rows and selected detail immediately. Inbox rows distinguish endpoints even when the message ID is the same. The timeline follows the latest submitted message or correlation ID independently of list navigation. Submitting a new search clears the previous result. Navigation cancels the previous list request. A new search cancels the previous timeline request. Editing the destination or limit, submitting a different correlation ID or repeating a peek cancels the previous peek.

## Local endpoint catalog

Set `MiniBus__Tooling__CatalogFile` to an absolute path to an [exported catalog](../MiniBus.Tooling.Core/README.md#export-an-endpoint-catalog). With local access enabled, GET `/api/tooling/catalog` reads that file on each request without SQL, Service Bus or telemetry. Each logical endpoint includes a replica count, declaration variants and a conflict flag. An unset path returns 404. An unreadable or invalid file returns 503. Shared hosts deny this file even to administrators. They can opt into a [restricted catalog](#shared-catalog).

Open **Catalog** locally or append `#catalog` to the dashboard URL. **By context** groups endpoints across environments and puts endpoints without a context under **Ungrouped (no context)**. **Flat list** shows the same snapshot in environment and endpoint order. Both show [business metadata](../MiniBus.Tooling.Core/README.md#add-business-context) when supplied. Reload after replacing the file. Replica counts come from declarations and do not measure running workers.

Search by a literal substring of an endpoint or owner name, ignoring case. While activity loads, **No observation** includes pending rows. The filter stays selected when the snapshot arrives and keeps only endpoints without a matching sample. Combine **Context**, **Tag** and **Health** to narrow the results. **Clear filters** restores every declaration in the current layout.

### System map

Choose **System map** to trace the entire local catalog. Expand a context or **Ungrouped** and select an endpoint to see incoming and outgoing paths. Follow either end of a path or choose **All routes** to reset. In **Route list**, use Tab and Enter to follow the same connections, one row per branch. **Endpoint directory** restores your filters.

The map matches environment, message identity and destination exactly. Commands and retries use queue inputs. Published events show each subscription, including self-subscriptions. Schedules use the matching send or publish mapping in that variant. A standalone schedule lacks an entity kind, so both queue and subscription matches are possible. Conflicting variants contribute all declared paths. **No declared consumer** means the file lacks a matching input. These paths cannot prove broker configuration, delivery or business effects.

### Endpoint pages

Choose an endpoint name in the directory or **Endpoint page** on the selected map node. Bookmark the exact pair, for example `#catalog?environment=dev&endpoint=Billing`. Follow dependency links within that environment. Settings come from worker declarations. Compare variants when replicas disagree. The optional activity file reports attempts across replicas, including retries. It cannot confirm business effects.

To enable local record shortcuts, set these public labels alongside the corresponding provider settings and restart the host.

- Set `MiniBus__Tooling__Sql__CatalogEnvironment=dev` if the configured SQL schema serves the declared persistent endpoints for dev. Inbox and outbox searches use the exact endpoint and declared persistence mode.
- Set `MiniBus__Tooling__Sql__ExclusiveSagaOwner=Billing` **only** if all saga rows in that schema belong to Billing. Active sagas filters by status across the schema. Saga rows lack an endpoint field. Leave this unset for shared saga tables.
- Set `MiniBus__Tooling__ServiceBus__CatalogEnvironment=dev` for the Listen connection or managed identity namespace. Use a complete catalog of consumers. Only inputs with one declared endpoint per queue or topic/subscription offer a shortcut. Check the prefilled destination and choose **Peek**.

Labels assert ownership and must match the connected deployment. They confer no access rights. Unbound providers and conflicting replicas have no shortcuts. Shared catalog pages omit provider shortcuts.

### Directory activity

Optionally set `MiniBus__Tooling__ActivityFile` to an absolute path to a trusted JSON snapshot from your monitoring system. Replace it atomically and reload the catalog. The local-only GET `/api/tooling/catalog/activity` returns 404 when unset and 503 for invalid or unreadable files. Either way the directory remains usable.

```json
{
  "startUtc": "2026-01-02T03:00:00Z",
  "endUtc": "2026-01-02T03:05:00Z",
  "endpoints": [
    { "environment": "dev", "endpoint": "Billing", "attempts": 28, "failures": 1, "isTruncated": false },
    { "environment": "dev", "endpoint": "Inventory", "attempts": 0, "failures": 0, "isTruncated": false }
  ]
}
```

Supply one completed UTC interval with both timestamps ending in `Z` and at most one row per exact environment and endpoint. Aggregate processing attempts across replicas, counting each retry attempt separately. Failures are a subset of attempts. Mark partial coverage with `isTruncated`. Omit unobserved endpoints. The separate Health view's processing export lacks environment and attempt totals.

**Failures** means at least one failure was observed, even in a truncated sample. Otherwise a truncated sample is **Incomplete**. Complete samples show **Inactive** for zero attempts and **No failures** for positive attempts without failures. **No observation** means no matching evidence. Check the displayed interval before drawing conclusions. These counts establish neither current availability nor business effects.


## Search and page through records

Choose a list and apply filters before saving, copying a link or exporting. Times are inclusive UTC bounds on inbox processing, outbox creation or saga update. Endpoint matching is exact. Message ID matches either incoming or outgoing outbox IDs. Message type applies to the stored outbox type. Use the timeline selector for a local message or correlation lookup. Truncated timelines show only the most recent fragments.

**Save search** keeps up to 20 searches in this browser profile per environment and endpoint. Open a saved search and choose **Remove search** to delete it. **Copy link** shares the view and applied filters in a URL fragment. Both reopen the first page under the recipient's permissions. Treat these values as sensitive. Anyone using the profile can read saved filters, and API queries may appear in server logs. Avoid saving identifiers on shared devices.

List requests accept `cursor` and outbox requests accept `messageType`. If more rows match, the response includes `X-MiniBus-Truncated: true` and `X-MiniBus-Next-Cursor`. Repeat the same query with that cursor to continue. Records can move between requests as state changes. **Export page** reruns the current page query through `/api/tooling/export/{list}`. The JSON contains timestamps and applicable status and attempt counts. It excludes identifiers, headers, errors and cursor values. The response signals truncation in the header.

## Message journeys

In local mode, submit a message or correlation ID with **Timeline**. Under **Message journey**, choose a trusted JSON export for the same environment and incident window. To prepare one, [capture structured processing logs](../MiniBus.Tooling.Cli/README.md#correlate-processing-diagnostics) and run

```sh
minibus diagnostics --logs processing.jsonl --by correlation --id flow-7 --include-identifiers > journey.json
```

Add `--outbox outbox.json` for historical SQL observations. The browser requires an exact ID match and rejects aliased or older unmarked reports. A Showcase command or replay ID can match the order before Inventory records an attempt. Limit the export to 4 MiB and 500 events. Protect the file as sensitive and delete it afterwards. The browser keeps it in memory until you clear it, submit another lookup or leave the view. Shared access excludes this feature.

Follow parent → message IDs to see branches. Compare recorded retries, dead-lettering and completion with current SQL observations. CLI gaps describe the export. Overlapping rows can describe the same operation. Multiple claims suggest possible replay. Processing completion alone cannot prove broker settlement when the host owns settlement. Check the recovery journal and business records separately. Reused IDs, fan-out and clock differences can make the order or parent ambiguous. Verify the IDs even when no warning appears.

For the [Showcase](../../samples/MiniBus.Samples.Showcase/README.md#presenter-script), compare selected-order snapshots during the outage and after recovery. The summary uses recorded invoice events, receipt dispatches and successful reservation rows. The journal separately confirms resubmission and original dead-letter settlement.

## Quarantine duplicate risk

In local **Outbox**, filter by **Quarantined** and select an operation. The preview reads the current SQL row by operation GUID, then checks the stored outgoing ID against each configured receiver’s SQL inbox in the same database. It cannot issue a recovery ticket or requeue a message. Shared deployments return 403 for GET `/api/tooling/quarantine-risk?operationId=<guid>`, including for administrators. A row outside quarantine returns 404.

Set `MiniBus__Tooling__QuarantineEvidenceDirectory` to a private absolute directory outside the web root, dedicated to one environment and database. Give the web host read access only. A trusted investigator supplies one file per operation, for example `11111111-1111-1111-1111-111111111111.json` using the lowercase GUID from **Full record**. Replace files atomically. Use exact sender and outgoing IDs and list only receivers authorized for **every** local viewer. Check historical routing and subscriptions yourself. The viewer cannot discover additional subscribers.

```json
{
  "sender": "Billing",
  "outgoingMessageId": "invoice-2481",
  "acceptance": { "source": "Broker trace", "atUtc": "2026-03-01T10:01:00Z" },
  "receivers": [
    { "endpoint": "Inventory", "effect": { "source": "Reservation ledger", "atUtc": "2026-03-01T10:02:00Z" } },
    { "endpoint": "Notifications" }
  ]
}
```

Supply optional acceptance and effect entries only for independently confirmed events. Use short non-sensitive source labels and UTC event times. Omit uncertain observations. The file is limited to 64 KiB and 32 distinct receivers. Missing files, invalid scope or mismatched identities leave receiver coverage unknown. Invalid observation times leave that confirmation unknown. Expired, absent or inaccessible inbox history cannot rule out processing. A confirmation does not count repeated deliveries or effects. [Reconcile all effects and check idempotency before recovery](../../docs/recover-outbox.md#preview-and-reconcile).

## Configuration

The API denies anonymous requests by default. For direct local development, set `MiniBus__Tooling__AllowLocalAccess=true` and bind to loopback. This allows requests from the local machine with a localhost or loopback host and no forwarding headers. Keep this setting disabled behind a reverse proxy or on shared machines.

For shared use, follow the [Entra hosting example](#shared-host-with-entra-id). The former global `MiniBus.Operator` grant no longer authorizes API access. The standalone app includes no identity provider. Configure a read-only SQL identity through a secret provider or `MiniBus__Tooling__Sql__ConnectionString`. The following example uses integrated authentication.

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

Set `MiniBus__Tooling__ServiceBus__ConnectionString` on the server to enable peeks. Use a Listen credential scoped to the destinations operators may inspect. Local readers can peek there. Shared reads also require a mapped destination and operator permission. Keep credentials out of URLs and the browser. Omitting the setting disables peeks. SQL and Service Bus can each run independently.

Submit a correlation ID with **Timeline**, select a queue or a topic and subscription, then choose **Peek**. Only exact, nonempty matches for the submitted ID are highlighted. Changing that ID resets the form. You can also peek without SQL. A peek samples up to 20 messages by default (1–100) without locking or settling them. Repeating it can show the same messages. An empty sample or missing match cannot establish delivery or rule out other dead letters. SQL history stays separate.

- `GET /api/tooling/dead-letters?queue=billing-queue&limit=20`
- `GET /api/tooling/dead-letters?topic=domain-events&subscription=inventory`

The browser adds `&groups=true` to receive the same rows in `messages` alongside failure groups, destination, limit, peek time and optional depth. Expand a group to see UTC enqueue hours and up to three representative sequences with delivery counts and traces. Groups use the contract and a fixed reason category. Unrecognized reasons appear as Other. Enqueue time can precede the failure. Group counts cover only this sample.

For independent DLQ depth, configure [management inventory](#operational-health) for the same namespace. The count can change between observations. Missing counts, an unmatched destination, access failures or an inventory timeout leave depth unknown. Set `MiniBus__Tooling__ServiceBus__TraceBase` to a trusted HTTPS viewer such as `https://traces.example.org/trace` without credentials, query or fragment. Links append the trace ID. Without a valid base, available IDs remain plain text.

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

Apply SQL schema scripts through 006. Open **Outbox**, choose a recovery state and select an operation for its attempts, retry and quarantine timestamps, claim age and failure code. The API accepts filters such as `GET /api/tooling/outbox?status=RetryDue`. JSON includes `statusName` alongside numeric `status`.

Set `MiniBus__Tooling__Sql__OutboxClaimLeaseSeconds` to the dispatcher lease rounded up to whole seconds only when it applies to all inspected rows. Otherwise leave it unset. The UI shows unknown expiry for claims and the API rejects the ExpiredClaim filter with HTTP 400. Reopen the view for a fresh snapshot.

## Operational health

Choose **Health** and use **Refresh** to take a new snapshot. The protected `GET /api/tooling/health` route returns the same observations as [minibus health](../MiniBus.Tooling.Cli/README.md#operational-health). Check each UTC timestamp. Missing sources and unknown counts display as unavailable, while measured zero stays visible.

**Historical counts** means the processing export was older than five minutes when the server returned the snapshot (`processing.isStale`). You can still inspect the affected messages. Check the exporter and refresh to confirm a newer timestamp and a cleared warning. Health starts in manual mode.

For live updates, choose 10, 30 (default) or 60 seconds and select **Start monitoring**. The first read starts immediately if idle. The interval starts after each read finishes, including a failed request. Changing it restarts the wait. **Refresh** is disabled during reads.

**Pause** cancels the current read and keeps the last displayed snapshot. **Resume** reads again. Opening a highlighted count suspends monitoring until you return to the snapshot. Leaving Health resets monitoring. Watch the individual source times during recovery. SQL can be unavailable while processing remains current.

- Configure SQL as above and apply scripts through 006. Inspect a highlighted backlog, expired claim, retry or quarantine count for an example outgoing message. Overdue sagas are active records idle for at least 24 hours across the schema. The linked search uses a representative correlation ID.
- Set `MiniBus__Tooling__ServiceBus__ManagementConnectionString` on the server for queue and subscription inventory. Use a namespace management credential only in a trusted host. Selecting a dead-letter count fills in the destination. **Peek** requires the separate Listen setting under [Dead-letter samples](#dead-letter-samples).
- Set `MiniBus__Tooling__ProcessingFile` to a trusted local file using the [processing export format](../MiniBus.Tooling.Cli/README.md#operational-health). The host supplies the export. Failure and retry counts open an example message timeline. A failed attempt can have no SQL history.

Records can change or expire between observation and inspection. Refresh to see the latest counts.

### Outbox progress

In **Health → SQL dispatch**, backlog includes in-flight work and excludes quarantine. Retries and expired claims can overlap. Oldest eligible age starts when the operation was ready (creation or retry time) and any claim lease had expired. **None** means no eligible work. With active claims and no matching lease setting, expiry and age are unknown.

Refresh twice, 1–300 seconds apart. The browser sends the previous SQL observation as the optional `since` parameter. Progress counts retained dispatch timestamps after that instant through the current observation, scaled to a per-minute rate. A quarantine does not count as a send. The first snapshot, a missing SQL read or an invalid interval leaves the rate unknown. Cleanup and clock differences can hide sends. A dispatch alone cannot establish downstream processing.

To check a local test endpoint, stop its only dispatcher and enqueue work. Keep monitoring until eligible age exceeds the interval. **No progress** means eligible work waited with zero observed sends. Check retries and expired claims before diagnosing a stopped worker. Restart dispatch and refresh to see sends and falling backlog. The dashboard cannot change worker state.

## Shared host with Entra ID

Bind each HTTPS host to one environment and one operational endpoint. Use a single-tenant [Entra app registration with app roles](https://learn.microsoft.com/en-us/entra/identity-platform/howto-add-app-roles-in-apps) per host. Assign users the least privilege needed. The endpoint suffix must match exactly.

| Role value | Cumulative access |
| --- | --- |
| `MiniBus.Viewer.Billing` | Session, inbox and outbox metadata including message and correlation IDs |
| `MiniBus.Operator.Billing` | Also peek the configured dead-letter destination |
| `MiniBus.Administrator.Billing` | Also download redacted inbox and outbox samples |

The .NET 10 example was compiled with Microsoft.Identity.Web 4.19.0 and an explicit Microsoft.Bcl.Cryptography 10.0.16 reference to address [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg). Use patched dependencies in the embedding ASP.NET Core app. Copy the built client into its wwwroot and configure AzureAd with the tenant ID, instance, client ID, callback path and a certificate or secret from a secure provider. Register the HTTPS sign-in callback in Entra. The example uses unmapped token claims and a host-supplied audit writer.

```csharp
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Identity.Web;
using MiniBus.Tooling.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"));
builder.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
{
    options.MapInboundClaims = false;
    options.TokenValidationParameters.RoleClaimType = "roles";
});
builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(
    new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser().Build());
builder.Services.AddSingleton<IMiniBusToolingAudit, AccessJournal>();
builder.Services.AddMiniBusToolingWeb(builder.Configuration);
var app = builder.Build();
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapMiniBusToolingWebApi();
app.MapFallbackToFile("index.html");
app.Run();

// Single-instance example. Provision a persistent, access-controlled volume outside wwwroot.
sealed class AccessJournal : IMiniBusToolingAudit
{
    private readonly SemaphoreSlim gate = new(1);

    public async Task RecordAsync(MiniBusToolingAccess access, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            await File.AppendAllTextAsync("/var/log/minibus/access.jsonl",
                System.Text.Json.JsonSerializer.Serialize(access) + "\n", token);
        }
        finally { gate.Release(); }
    }
}
```

Record authorized attempts before provider reads. Each event includes UTC time, actor (oid or name identifier), environment, endpoint, role and operation. An event does not establish a successful response. Missing or failing audit storage returns 503. For replicas use a centralized append-only sink. Protect logs, configure retention and suppress raw request paths and query strings in host logging.

```json
{
  "MiniBus": {
    "Tooling": {
      "AllowLocalAccess": false,
      "Shared": { "Environment": "Production", "Endpoint": "Billing", "Entity": "billing-queue" },
      "Sql": {
        "ConnectionString": "Server=example.database.windows.net;Database=MiniBus;Authentication=Active Directory Managed Identity;Encrypt=True"
      },
      "ServiceBus": { "FullyQualifiedNamespace": "example.servicebus.windows.net" }
    }
  }
}
```

Enable the host's system-assigned identity. Grant [Azure SQL](https://learn.microsoft.com/en-us/sql/connect/ado-net/sql/azure-active-directory-authentication) SELECT only on the necessary inbox and outbox data. Grant [Service Bus Data Receiver](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-managed-service-identity) only on the endpoint's queue or subscription. Remove both broker connection strings before setting the namespace. For a subscription set Shared:Topic to its parent and Shared:Entity to the subscription name. Omit Entity to disable shared peeks. Never map a destination containing unrelated endpoints' traffic.

GET /api/tooling/session supplies the environment, endpoint and role label. Keep these settings fixed for the deployment. Shared requests cannot use health, saga or timeline views because ownership cannot be proven across all their sources. Shared record responses strip headers and error text. GET /api/tooling/export/outbox accepts outbox filters and returns only status, creation and dispatch times and attempt count. Administrators can also use GET /api/tooling/export/inbox for processing times. Saga export is local only. Treat interactive IDs as sensitive even though exports omit them. No role grants message bodies, full saga state or recovery actions.

### Shared catalog

To let Billing viewers trace connections to Inventory, configure `MiniBus:Tooling:Shared` in the embedding host as follows.

```json
{
  "Environment": "Production",
  "Endpoint": "Billing",
  "Entity": "billing-queue",
  "Catalog": [
    { "Endpoint": "Billing", "File": "/private/catalog/billing.json" },
    { "Endpoint": "Inventory", "File": "/private/catalog/inventory.json" }
  ]
}
```

Use one [export](../MiniBus.Tooling.Core/README.md#export-an-endpoint-catalog) per endpoint with all its replicas in that environment. Keep absolute paths outside the web root, restrict writes to trusted publishers and replace files atomically. Keep configuration fixed while serving requests. Remove Catalog to disable shared discovery.

The session requires a Billing role. Assign an additional exact role such as `MiniBus.Viewer.Inventory` to include Inventory. Any scoped role grants catalog visibility for that endpoint only. The session flag `sharedCatalog` enables **Catalog** when at least one configured entry is authorized. GET `/api/tooling/catalog` accepts no query parameters in shared mode. The server audits each selected endpoint as Catalog before reading any export. An audit failure, duplicate authorized entry or invalid selected file returns 503 without partial data.

Search by name or follow a declared connection. The response includes the environment, authorized endpoint names and distinct source, target and operation triples. Connections require matching contract, address and queue or topic kind. Conflicting declarations and schedules without a unique kind contribute no edges. Missing connections cannot establish absence of traffic. Shared bookmarks reveal no details for unknown or inaccessible endpoints. Local files, activity, raw declarations and provider shortcuts stay unavailable. Records, exports and peeks remain scoped to Billing.
