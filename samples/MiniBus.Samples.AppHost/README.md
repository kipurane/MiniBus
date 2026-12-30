# MiniBus.Samples.AppHost

Aspire AppHost for the local MiniBus reference environment.

The AppHost composes the existing Billing Function App, Inventory Function App, Billing SQL outbox dispatcher Function App, `MiniBus.Tooling.Web`, and the supporting SQL Server, Azurite, and Azure Service Bus emulator containers with one shared set of local settings. It also runs the Billing sample's SQL schema applier as a one-shot startup resource before the SQL-backed hosts start.

## Prerequisites

On Windows, follow the [PowerShell setup and launch instructions](../../README.md#windows-setup-in-powershell). Direct Windows launches default to Podman. Set `$env:ASPIRE_CONTAINER_RUNTIME = 'docker'` to use Docker for a direct launch. The shell examples below use Podman.

- Podman with Linux containers and a Compose provider such as `podman-compose`
- Azure Functions Core Tools for the Function App projects
- .NET SDK from `global.json`
- Explicit EULA acceptance when starting the local SQL Server and Azure Service Bus emulator containers

## Automated verification

With the prerequisites above and Python 3.8+, run this from the repository root if you accept the SQL Server and Service Bus emulator terms.

```bash
ACCEPT_EULA=Y python3 eng/verify_aspire.py
```

The command builds the AppHost serially and starts it using temporary project settings, session containers and free ports. You can leave the Billing Compose stack and its Functions running. Podman is the default. Set `MINIBUS_CONTAINER_RUNTIME=docker` for Docker.

The verifier waits up to four minutes for the Dashboard, SQL Server, Azurite, emulator topology, schema application, all three Functions hosts and read-only tooling queries. It then uses the built Billing seed command once and polls for up to 150 seconds. Success requires the seed and event inbox records, the dispatched event, receipt and Inventory command, the active invoice saga, its dispatched scheduled timeout and the matching Inventory reservation. The seven-day timeout does not need to fire.

Failures identify the pending checks without printing credentials, raw service logs or customer data. Interrupting the verifier triggers shutdown. If cleanup cannot be verified, inspect the printed run name before removing resources. Run `python3 eng/test_verify_aspire.py` for offline regression checks.

## Run

From the repository root, run [`./eng/test-integration.sh --preflight`](../../README.md#run-local-integration-tests) to check the default Dashboard, telemetry, resource service, Functions and infrastructure ports before launching. The report identifies reusable Aspire containers and conflicting Billing services.

For default ports, stop any manually started compose stack first so the AppHost can own the local emulator and SQL ports. Alternatively, use [port overrides](#port-overrides) to leave Billing running.

```bash
cd samples/MiniBus.Samples.Billing.FunctionApp/servicebus-emulator
MSSQL_SA_PASSWORD=unused-for-teardown podman compose down
cd ../../..
```

The AppHost generates a fresh local SQL password and uses session containers by default. A configured mssql-sa-password keeps the manual stack persistent. Web tooling uses a separate read-only SQL login and enables direct loopback access. To force a clean rebuild of the AppHost infrastructure, remove the `minibus-aspire-*` containers with Podman after stopping the AppHost.

Run the AppHost from the repository root and accept the local emulator/container licenses:

```bash
ACCEPT_EULA=Y ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project samples/MiniBus.Samples.AppHost/MiniBus.Samples.AppHost.csproj
```

Wait in the Aspire dashboard until the `sql`, `functions-storage`, and `servicebus-emulator` resources are running. The existing Service Bus emulator topology remains the source of truth:

- `billing-queue`
- `inventory-queue`
- `billing-receipts`
- `domain-events`
- `billing`
- `billing-timeouts`

Wait for the `billing-sql-schema-apply` resource to complete. It runs the same idempotent MiniBus SQL schema scripts used by the manual sample workflow, so existing schema objects are left in place and missing objects/migrations are created before the SQL-backed hosts start.

The AppHost passes these shared settings to the orchestrated projects:

- `ServiceBus`
- `AzureWebJobsStorage`
- `BillingSql`
- `BillingSqlSchema`
- `BillingOutboxDispatchSchedule`
- `BillingOutboxDispatchMaxBatches`
- `MiniBus__Tooling__Sql__ConnectionString`
- `MiniBus__Tooling__Sql__SchemaName`

The Function Apps use distinct local ports so Azure Functions Core Tools can run them side by side:

- Billing Function App: `7071`
- Inventory Function App: `7072`
- Billing outbox dispatcher Function App: `7073`

Seed the Billing workflow from another terminal:

```bash
./samples/MiniBus.Samples.Billing.FunctionApp/seed-local.sh
```

Use the Aspire dashboard to open `MiniBus.Tooling.Web` and inspect inbox, outbox, saga, and timeline state from the same Billing SQL database.

## Configuration

Local defaults live in `appsettings.json` and match the existing sample scripts:

- Service Bus emulator connection string uses `UseDevelopmentEmulator=true`.
- Billing SQL points at the SQL Server port exposed by the AppHost SQL container.
- `billing-sql-schema-apply` runs before the Billing Function App, Billing outbox dispatcher, and `MiniBus.Tooling.Web` start.
- Functions storage uses Azurite through `UseDevelopmentStorage=true`.
- The dispatcher drains every 15 seconds with a maximum of 5 batches.
- `accept-eula` defaults to `N`; set `ACCEPT_EULA=Y` when starting the AppHost.
- The Functions storage connection parameter is `functions-storage-connection-string`; the Azurite container resource is `functions-storage`.

Override values through normal Aspire configuration, user secrets, or environment variables when needed. Keep the AppHost on its local disposable SQL instance. The schema step provisions a local tooling login.

## Manual Fallback

The AppHost is the preferred full-stack local entry point, but not a replacement for the manual scripts. The documented `run-local.sh`, `seed-local.sh`, `apply-sql-schema-local.sh`, and `drain-outbox-local.sh` paths remain supported for focused troubleshooting and acceptance-test setup.

## Port overrides

For a manual launch alongside Billing, choose unused ports. If you accept the local container terms, run this example from the repository root.

```bash
ACCEPT_EULA=Y ASPIRE_CONTAINER_RUNTIME=podman \
  Ports__Sql=21433 Ports__Amqp=25672 Ports__EmulatorHttp=25300 \
  Ports__Blob=20000 Ports__Queue=20001 Ports__Table=20002 \
  Ports__Billing=27071 Ports__Inventory=27072 Ports__Dispatcher=27073 \
  dotnet run --project samples/MiniBus.Samples.AppHost
```

Each omitted port retains its default. Infrastructure overrides update the shared local SQL, Service Bus and Azurite settings for schema setup, Functions and tooling. Use the same endpoints for separately launched clients such as the seed command. Dashboard, OTLP and resource service URLs come from the launch profile. To override them, use `--no-launch-profile` with `ASPNETCORE_URLS`, `ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL` and `ASPIRE_RESOURCE_SERVICE_ENDPOINT_URL`.

Aspire uses distinct container names. For disposable integration services, use [isolated runs](../../README.md#isolated-runs).
