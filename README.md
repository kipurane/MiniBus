# MiniBus

MiniBus is a **.NET 10** messaging framework for **Azure Functions** (isolated worker) and **Azure Service Bus**. Write C# handlers without Azure SDK types. MiniBus routes commands and events, retries failed deliveries, and tracks workflows across messages with sagas.

With SQL Server or Azure SQL, you can detect duplicate deliveries and commit saga state and outgoing messages together. The [Billing sample](samples/MiniBus.Samples.Billing.FunctionApp/README.md) shows both direct delivery and the SQL inbox and outbox.

**Preview** · [Try the sample](#try-the-billing-workflow) · [Create a Function App](#create-a-function-app) · [Package guides](#projects) · [Verify a change](#verification-command) · [Breaking changes](CHANGELOG.md#breaking-changes)

## Try the Billing workflow

Run this [acceptance test](tests/MiniBus.AcceptanceTests/ReferenceSolutionAcceptanceTests.cs) from the repository root with the [.NET SDK](global.json). You can try it without an Azure account, containers, or a Functions host.

```bash
dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~Tier1_SampleStyleBillingWorkflow
```

Expect one passing test. It sends `CreateInvoice` through the processor with a recording sender and checks three outcomes.

- [Billing](samples/MiniBus.Samples.Billing.FunctionApp/Handlers/CreateInvoiceHandler.cs) publishes `InvoiceCreated` and requests a receipt.
- [Inventory](samples/MiniBus.Samples.Inventory.FunctionApp/README.md) reserves one item for the invoice.
- The [Billing saga](samples/MiniBus.Samples.Billing.FunctionApp/Sagas/BillingSaga.cs) schedules a payment timeout seven days ahead.

### What a handler looks like

This simplified Billing handler publishes the event that starts the saga. The trigger, connection settings, and topic name stay in the host.

```csharp
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;

public sealed record CreateInvoice(string InvoiceId, string CustomerId, decimal Amount) : ICommand;
public sealed record InvoiceCreated(string InvoiceId, string CustomerId, decimal Amount) : IEvent;

public sealed class CreateInvoiceHandler : IHandleMessages<CreateInvoice>
{
    public Task Handle(
        CreateInvoice message,
        MiniBusContext context,
        CancellationToken cancellationToken)
    {
        return context.Publish(
            new InvoiceCreated(message.InvoiceId, message.CustomerId, message.Amount),
            cancellationToken);
    }
}
```

The saga uses `InvoiceId` to match the timeout to the original invoice. You can [test a handler directly](src/MiniBus.Testing/README.md#handler-example) or [advance time and deliver the timeout](src/MiniBus.AzureFunctions.Testing/README.md#control-time-and-saga-delivery) in a processor test.

<details>
<summary>Run Billing and Inventory with Aspire, SQL Server, Azurite, and the Service Bus emulator</summary>

Install the [AppHost prerequisites](samples/MiniBus.Samples.AppHost/README.md#prerequisites), including Functions Core Tools and Podman. Check `python3 eng/verify.py preflight` for port conflicts. If you accept the SQL Server and Service Bus emulator terms, run this from the repository root.

```bash
ACCEPT_EULA=Y ASPIRE_CONTAINER_RUNTIME=podman \
  dotnet run --project samples/MiniBus.Samples.AppHost
```

Wait for `billing-sql-schema-apply` to finish and the three Functions hosts to start. In a second terminal at the repository root, seed one invoice. With default ports, leave the `ServiceBus` environment variable unset so the script uses the local emulator.

```bash
./samples/MiniBus.Samples.Billing.FunctionApp/seed-local.sh
```

Open `MiniBus.Tooling.Web` from the Aspire dashboard to inspect Billing's inbox, outgoing messages, and active saga. The interactive AppHost keeps its containers. For a disposable run that checks the results and shuts down automatically, use [isolated Aspire verification](samples/MiniBus.Samples.AppHost/README.md#automated-verification).

</details>

<a name="golden-path"></a>

## Create a Function App

The preview uses locally built packages. From the repository root in Bash, [pack and verify the starter](eng/verify-templates.sh) in a temporary profile, then install the template for your user and build your app.

```bash
./eng/verify-templates.sh
dotnet new install artifacts/packages/MiniBus.Templates.0.1.0-preview.1.nupkg
dotnet new minibus-functionapp -n Contoso.Orders.FunctionApp
dotnet build Contoso.Orders.FunctionApp \
  --source "$PWD/artifacts/packages" --source https://api.nuget.org/v3/index.json
```

For later restores, keep `artifacts/packages` available as a NuGet source. The [starter](src/MiniBus.Templates/content/MiniBus.AzureFunctions.ServiceBus/README.md) receives `SubmitOrder` from the `starter-commands` queue and publishes `OrderSubmitted` to the `starter-events` topic. Create those entities in your emulator or Azure namespace and configure the `ServiceBus` setting before running the host. Keep credentials out of source control.

### Endpoint setup

For an existing app, start with [MiniBus.Core](src/MiniBus.Core/README.md), [MiniBus.AzureServiceBus](src/MiniBus.AzureServiceBus/README.md), and [MiniBus.AzureFunctions](src/MiniBus.AzureFunctions/README.md). See the [Billing registration](samples/MiniBus.Samples.Billing.FunctionApp/MiniBusFunctionAppConfiguration.cs) for a complete example.

1. Register the serializer, handlers, and any sagas explicitly. Use `AddMiniBusAzureFunctions` to name the endpoint and configure retries.
2. Configure the Service Bus client, sender, and routes. For delayed event retries, [map a queue owned by the consuming endpoint](src/MiniBus.AzureServiceBus/README.md#delayed-retry-queues) so other subscribers do not receive the retry.
3. Delegate the trigger to `MiniBusProcessor`. Set `AutoCompleteMessages = false` when passing `ServiceBusMessageActions` so MiniBus owns settlement. [Generated wrappers](src/MiniBus.AzureFunctions/README.md#generated-wrappers) do this automatically.
4. Enable [startup validation](src/MiniBus.AzureFunctions/README.md#validate-endpoint-configuration-at-startup) for the messages you receive. Without a matching handler or saga, a message can complete without running business code.

### Stable message identities

Give contracts names that survive a CLR type or assembly rename. In `AddMiniBusAzureFunctions`, map the name to write first, then any older names to accept when reading.

```csharp
options.MessageIdentities.Map<CreateInvoice>(
    "billing.create-invoice", "Old.Contracts.CreateInvoice, Old.Contracts");
```

Names are case-sensitive. Unmapped types use assembly-qualified names. Share the [same mappings](samples/MiniBus.Samples.Contracts/SampleMessageIdentities.cs) across consumers, producers, and separate outbox dispatchers. Deploy readers first and keep aliases until queued, scheduled, and outbox messages have drained, including during rollback. Aliases cannot convert incompatible payloads.

## Architecture

A [Service Bus trigger](samples/MiniBus.Samples.Billing.FunctionApp/BillingInputFunction.cs) passes the delivery to the [processor](src/MiniBus.AzureFunctions/Processing/MiniBusProcessor.cs). It resolves the contract, deserializes the body, runs registered handlers in sequence, then invokes matching sagas. Each processing attempt gets its own dependency injection scope. New messages inherit the correlation ID and record the incoming message ID as their cause.

**Delivery is at least once.** A crash after Service Bus accepts a send can cause a repeat. Make consumers idempotent. Review [retry limits and permanent failures](src/MiniBus.AzureFunctions/README.md#permanent-failures-and-retry-limits), [settlement failures](src/MiniBus.AzureFunctions/README.md#settlement-failures), and [sensitive data settings](src/MiniBus.AzureFunctions/README.md#sensitive-data) before deploying.

### SQL persistence

By default the starter sends directly to Service Bus. With [SQL Server or Azure SQL persistence](src/MiniBus.Persistence.Sql/README.md#inbox-and-outbox-behavior) and both inbox and outbox enabled, processing changes in three ways.

1. The inbox reserves the endpoint and logical message ID before loading the payload. Committed duplicates skip handlers and sagas.
2. MiniBus commits the inbox record, outgoing operations, and SQL saga changes in one transaction before completing the incoming message. Separate business transactions, HTTP calls, and Blob writes remain outside it.
3. A dispatcher sends committed operations independently. Completion does not wait for dispatch. Replays use the same outgoing message ID.

Apply the [schema scripts](src/MiniBus.Persistence.Sql/Schema/) in filename order, register `AddMiniBusSqlPersistence`, and [configure a dispatcher](src/MiniBus.Persistence.Sql/README.md#choosing-an-outbox-dispatch-host). Manual dispatch is the default. Messages stay pending until a [timer](samples/MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp), worker, or hosted dispatcher drains the outbox.

When [sharing an outbox table](src/MiniBus.Persistence.Sql/README.md#sharing-an-outbox-table), workers claim rows from all producers by default. Set `OutboxClaimEndpointName` if a worker handles only one producer. [Check dispatcher health](src/MiniBus.Persistence.Sql/README.md#checking-dispatcher-health) for each producer and monitor pending age, expired claims, retries, and quarantine.

### Azure Storage payload persistence and audit blobs

[Blob Storage](src/MiniBus.Persistence.AzureStorage/README.md) can replace large message bodies with references and write optional audit records. Keep payloads through the longest scheduling, retry, and replay window. Retention metadata alone does not delete blobs.

### Upgrade notes

Read the [breaking changes](CHANGELOG.md#breaking-changes) before upgrading, including the required saga version token and changes to retry routing and SQL claim ownership. Stop old dispatchers and apply all [SQL migrations](src/MiniBus.Persistence.Sql/README.md#setup) before starting new workers.

## Projects

| Task | Package guides |
| --- | --- |
| Define messages, handlers, and sagas | [Core](src/MiniBus.Core/README.md) |
| Route messages and run triggers | [AzureServiceBus](src/MiniBus.AzureServiceBus/README.md) · [AzureFunctions](src/MiniBus.AzureFunctions/README.md) |
| Store workflow state, payloads, and audits | [Persistence.Sql](src/MiniBus.Persistence.Sql/README.md) · [Persistence.AzureStorage](src/MiniBus.Persistence.AzureStorage/README.md) |
| Test handlers, retries, and redelivery | [Testing](src/MiniBus.Testing/README.md) · [AzureFunctions.Testing](src/MiniBus.AzureFunctions.Testing/README.md) |
| Scaffold apps, generate triggers, and check configuration | [Templates](src/MiniBus.Templates/README.md) · [SourceGenerators](src/MiniBus.AzureFunctions.SourceGenerators/README.md) · [Analyzers](src/MiniBus.Analyzers/README.md) |
| Inspect messages and workflows | [Tooling.Cli](src/MiniBus.Tooling.Cli/README.md) · [Tooling.Web](src/MiniBus.Tooling.Web/README.md) |
| Build tooling integrations | [Tooling.Core](src/MiniBus.Tooling.Core/README.md) · [Tooling.Sql](src/MiniBus.Tooling.Sql/README.md) · [Tooling.AzureServiceBus](src/MiniBus.Tooling.AzureServiceBus/README.md) |

### Operational tooling

Use the read-only [web UI](src/MiniBus.Tooling.Web/README.md) to follow a message through SQL inbox, outbox, and saga records. The CLI also supports [Service Bus inventory and dead-letter inspection](src/MiniBus.Tooling.Cli/README.md#azure-service-bus-inspection) independently of SQL.

To run these examples from source, replace `minibus` with `dotnet run --project src/MiniBus.Tooling.Cli --`. The first two commands use your SQL connection string in `MINIBUS_SQL`. The last reads `MINIBUS_TOOLING_SERVICEBUS_CONNECTION_STRING` and leaves the messages in the dead-letter queue.

```bash
minibus --connection-string "$MINIBUS_SQL" inbox list --endpoint Billing
minibus --connection-string "$MINIBUS_SQL" show correlation --correlation-id correlation-1 --format json
minibus broker dlq peek --queue billing-queue --limit 10
```

For host diagnostics, see [structured logs](src/MiniBus.AzureFunctions/README.md#structured-processing-logs), [OpenTelemetry traces](src/MiniBus.AzureFunctions/README.md#opentelemetry-processing-traces), and [metrics](src/MiniBus.AzureFunctions/README.md#processing-metrics).

## Development workflow

Use the [architecture review](docs/architecture-review.md) to compare MiniBus with NServiceBus and MassTransit. The [OpenSpec backlog](openspec/backlog.md) tracks reliability fixes, verification evidence, and planned work.

### Verification command

From the repository root, run `python3 eng/verify.py quick` for the solution and client checks. Use Python 3.8+, the repository .NET SDK and Node.js 24. Run `python3 eng/verify.py --help` for all modes.

| Mode | Checks |
| --- | --- |
| `preflight` | [Report prerequisites](#run-local-integration-tests) without starting services. A completed report can show blockers and exit zero. |
| `quick` | Restore, build, run offline tests and build the client. Select `quick solution` or `quick client` for one job. |
| `integration` | Require SQL Server, Azurite and emulator tests. Add [`--isolated`](#isolated-runs) alongside running consumers or `--solution` for the entire solution. Both flags can be combined. |
| `aspire` | Run the [isolated Billing and Inventory workflow](samples/MiniBus.Samples.AppHost/README.md#automated-verification). |
| `release` | Verify clean and incremental packages, consumers and published assets. |
| `audit` | Run [dependency audits](#dependency-audits) for NuGet and npm. Select `audit nuget` or `audit npm` for one ecosystem. |
| `full` | Run the preceding modes in order, using isolated integration. Stop on the first nonzero exit. |

Full requires all stage prerequisites, including the container runtime, Functions Core Tools and network access. If you accept the SQL Server and Service Bus emulator license terms, run `ACCEPT_EULA=Y python3 eng/verify.py full`. The isolated runners remove their own services. All modes disable live Azure Service Bus tests even when the shell has live credentials. Use the [separate opt-in command](tests/MiniBus.AzureServiceBus.IntegrationTests/README.md) for a dedicated namespace.

Set `MINIBUS_VERIFICATION_REPORT` to collect [verification reports](#verification-reports) for any mode, including `quick`. Both `full` and combined `audit` produce a consolidated summary.

<details>
<summary>Pull request checks, release packages, and dependency audits</summary>

### Pull request checks

The [verification workflow](.github/workflows/verify.yml) runs three independent jobs on pull requests, merge groups, pushes to `main` and manual dispatch. No job needs service credentials, a container runtime or license acceptance.

Run `python3 eng/verify.py quick solution` for restore, build, Python runner checks and serial .NET tests with the offline filter.

The filter excludes the local service fixtures in [the integration runner](eng/run-integration.py) and the `LiveAzureServiceBus` category. Unit and direct delivery tests in the same projects still run. Register new local service fixtures in `SUITES` to keep the infrastructure-free and integration runs in sync.

On its clean worker, CI adds `--check-emulator-skips` after `quick solution`. This [offline check](tests/MiniBus.AcceptanceTests/README.md#running-without-the-emulator) requires port 5672 to be unavailable.

Run `python3 eng/verify.py quick client` for the locked npm install, TypeScript check and Vite build in `src/MiniBus.Tooling.Web/ClientApp`. The bundle goes to `../wwwroot` relative to the client.

Run the Release package job from the repository root with Git, Python 3, Bash, Node.js 24 on `PATH` and a stable .NET 10 SDK. The check selects the latest installed .NET 10 feature band in its temporary copy and prints both versions.

```bash
python3 eng/verify.py release
```

The check copies tracked working files into a temporary directory, times clean and incremental solution packs, runs the installed CLI and builds a generated Function App against the clean packages. It changes the client in that copy to verify packaged assets and published HTML. It also checks that the verifier rejects missing, extra and stale assets and that a real pack fails on a mismatched React dependency without rewriting the lockfile. Timings include restore and depend on local caches.

Web pack and publish run `npm ci` before Vite, replacing any existing `ClientApp/node_modules`. CI caches npm downloads by lockfile. Ordinary .NET builds still use the checked-in assets.

The [SQL package check](eng/verify-sql-package.py) requires Python 3 and .NET SDKs 10 and 11. Run `python3 eng/verify-sql-package.py` to compare the packaged scripts with source and build a clean consumer under each SDK.

### Dependency audits

The [dependency workflow](.github/workflows/audit.yml) runs on pull requests, merge groups, manual dispatch and Mondays at 05:17 UTC. **High and critical findings fail the affected job.** Lower severities are reported for review. Check the package name, resolved version, severity and advisory links in the job log. Update the affected dependency or its parent and rerun the check. A failed advisory lookup also fails the job.

Run the checks from the repository root with Python 3, the repository SDK, Node.js 24 and access to NuGet and npm.

```bash
python3 eng/verify.py audit nuget
python3 eng/verify.py audit npm
```

The [NuGet audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) forces solution restore and checks direct and transitive packages. Aspire selects its Dashboard for the SDK host. CI requires the matching package on Linux x64 and macOS ARM64. To verify a specific host locally, append `--expected-rid linux-x64` or `--expected-rid osx-arm64` to the NuGet command. This checks the resolved platform without changing it.

The npm check reads the tooling client's lockfile, including transitive, development and optional dependencies. It requires no install. Run `python3 eng/test_audit_dependencies.py` for offline policy tests.

</details>

<details>
<summary>Verification reports and JSON formats</summary>

### Verification reports

The shared command prints a fresh directory beside the requested JSON path on each run.

```bash
MINIBUS_VERIFICATION_REPORT=artifacts/run.json python3 eng/verify.py quick
```

Each directory contains `summary.json` and the current run’s stage files, such as `quick.json`, `integration.json`, `nuget.json` and `npm.json`. The directory name is the summary’s `runId`. Reusing the base preserves previous directories. For concurrent runs, read the printed directory because each run updates the shared path. Remove old directories when you no longer need them.

The requested path receives a version 2 snapshot at startup and after each stage. For a single stage it ends with the original version 1 report plus the directory identifier when evidence is available. Full and combined audit retain the version 2 summary. Consumers of the former suffixed paths should use the run directory.

Version 2 records command, run ID, outcome, reason, elapsed seconds and ordered `stages`. Each stage records its name, elapsed seconds, execution outcome and available version 1 `report`. A successful preflight can contain blocked predictions. Failure or handled cancellation leaves later stages `not_started`. A hard stop can leave a `running` snapshot. Missing evidence fails a successful stage. Quick records Python suites and build steps as checks, offline .NET totals from temporary TRX files and excluded infrastructure and live Azure checks.

#### Direct runner reports

Set `MINIBUS_VERIFICATION_REPORT` to a separate JSON path for each invocation of `eng/test-integration.sh` (including preflight, isolated and solution runs), `eng/verify_aspire.py`, `eng/verify-release.py` or `eng/audit_dependencies.py`.

```bash
MINIBUS_VERIFICATION_REPORT=artifacts/reports/preflight.json ./eng/test-integration.sh --preflight
MINIBUS_VERIFICATION_REPORT=artifacts/reports/npm.json python3 eng/audit_dependencies.py npm
```

The command creates parent directories and replaces the file atomically at exit. Use a fresh path to avoid reading stale evidence after a forced stop or missing Python. A write failure fails an otherwise successful command. Preflight still exits zero when it completes with blockers. Raw command output, exception messages, test names and connection settings stay out of JSON.

Version 1 has `schemaVersion`, `command`, `outcome`, `reason`, `durationSeconds`, `suites` and `cleanup`. Each suite has a stable `name`, an outcome and reason, duration, `unit` and `counts` for passed, failed and skipped results.

- Sum rows with `unit` equal to `test` for observed TRX totals. Local fixtures are separate, with remaining solution results grouped by live Azure, test project or unmatched tests. Case durations are summed and can overlap. A missing required case can fail a suite without adding a failed test.
- Rows with `unit` equal to `check` cover individual stages and command validation. Durations use elapsed seconds. Predictions, exclusions, untimed observations and unstarted checks use zero.
- `skipped` means the adapter reported a skip. A required skip fails the enclosing command. `excluded` means deliberately outside the selection. `blocked` means prerequisites or an earlier failure prevented execution. `failed` includes handled cancellation. A successful check reports `passed`.
- `cleanup` records `passed`, `failed` or `not_required` and duration for disposable Compose resources, Aspire shutdown or the release workspace. Shared services and external CI cleanup remain outside the command's ownership.

</details>

<details>
<summary>Run local integration tests with isolated or shared services</summary>

### Run local integration tests

Run `python3 eng/verify.py preflight` from the repository root to check integration and [Aspire](samples/MiniBus.Samples.AppHost/README.md) prerequisites. It also checks the active Node.js 24 executable and availability of a stable .NET 10 SDK for Release. A newer SDK selected at the repository root is fine if .NET 10 is installed alongside it. Release blockers do not prevent integration checks. It inspects the local runtime, container identity, published ports, health where available, current emulator startup logs and TCP listeners. It starts no services or tests and suppresses raw probe output. A completed report exits zero even when it finds blockers.

- **Ready** means the command can attempt startup or reuse the indicated services. Image pulls, database queries and application behavior remain unverified.
- **Blocked** means a prerequisite is missing or a port is unavailable. The integration command requires Billing before any fixture runs. Check unidentified listeners before stopping anything. Billing Compose and Aspire need the same six infrastructure ports, and ports 7071 and 7072 can indicate competing message consumers.
- **Skipped** applies to live Azure tests, which this runner always disables.

Preflight uses Podman by default. Set `MINIBUS_CONTAINER_RUNTIME=docker` for Docker. Read the results for the command you plan to run. The overall JSON outcome can be blocked even when your mode is ready.

| Command | Preflight result |
| --- | --- |
| `integration` | Shared Billing suite results. Active sample consumers can take messages from these tests. |
| Manual AppHost launch | **Aspire launch** checks the default HTTPS profile and fixed ports. |
| `integration --isolated` | **Isolated integration** checks the runtime API, Compose and a positive Billing readiness timeout. |
| `aspire` | **Isolated Aspire** checks the runtime CLI and Functions Core Tools. |

Both isolated modes used by `full` require Python, the selected .NET SDK and `ACCEPT_EULA=Y` if you accept the container terms. Preflight briefly binds and releases each mode’s loopback ports. Existing default-port listeners can stay running. Recheck before startup because port availability can change.

Install Python 3.8+, the repository's .NET SDK and a Compose provider. Start your container runtime. On macOS use `podman machine start` if the machine is stopped.

#### Isolated runs

To keep a developer stack and its Functions consumers running, use a fresh Compose project. If you accept the Service Bus emulator and SQL Server terms, run the following command.

```bash
ACCEPT_EULA=Y python3 eng/verify.py integration --isolated
```

Add `--solution` to run the full solution serially. The runner allocates six loopback ports, verifies container mappings, health and emulator topology, then directs every local integration fixture to the project's SQL Server, Azurite and emulator. It ignores external test settings and disables live Azure. Default port conflicts in preflight do not block this mode.

The runner removes its project on success, failure, Ctrl+C or SIGTERM. If cleanup fails or the process is forcibly killed, inspect the printed `minibus-test-…` project name and remove only its containers and networks. See [AppHost port settings](samples/MiniBus.Samples.AppHost/README.md#port-overrides) for manual Aspire launches.

For the running reference workflow, use [isolated Aspire verification](samples/MiniBus.Samples.AppHost/README.md#automated-verification). It builds the AppHost, seeds one invoice and checks SQL state and Inventory handling.

#### Shared runs

Stop the Billing and Inventory Function hosts so they cannot consume test messages.

If you accept the Service Bus emulator and SQL Server container terms, run this from the repository root.

```bash
ACCEPT_EULA=Y python3 eng/verify.py integration
```

The command checks the Podman API and starts the Billing Compose stack if needed. It waits for the current emulator startup to load the topology and for local ports 5672, 14333 and 10000 to respond. Set `MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS` to change the 180-second readiness timeout.

It runs the emulator and SQL-backed acceptance tests, SQL persistence, SQL tooling and Azure Storage integration fixtures in sequence. It uses local Testcontainers for the standalone SQL and Azurite fixtures and ignores external test connection strings. Missing reports, missing cases, skips and failures all fail the command. Live Azure tests stay off.

For the full solution, use `python3 eng/verify.py integration --solution`. It runs `dotnet test MiniBus.sln -m:1` with the same local setup and checks the test reports for every required local case. The live Azure tests remain disabled. Run only one command at a time so broker consumers do not compete.

The stack stays running. Run `python3 eng/verify.py integration` to reuse it. Stop the sample services when you finish.

```bash
podman compose -f samples/MiniBus.Samples.Billing.FunctionApp/servicebus-emulator/compose.yaml stop
```

Run `python3 eng/test_integration_runner.py` for offline checks of the runner itself.

### Integration CI

The [integration workflow](.github/workflows/integration.yml) runs on pull requests, merge groups, pushes to `main` and manual dispatch. It uses the same command and required test list as local verification. On Ubuntu it selects Docker Compose with `MINIBUS_CONTAINER_RUNTIME=docker` and removes the Billing stack after the run. Podman remains the local default.

The job requires no Azure credentials. If you accept the Service Bus emulator and SQL Server container terms for CI, set the GitHub Actions repository variable `MINIBUS_CI_ACCEPT_EULA` to `Y`. The job fails if acceptance is missing, a dependency is unavailable, or a required test fails, skips or goes missing.

The [ruleset for `main`](https://github.com/kipurane/MiniBus/rules/29435615) requires **SQL Server, Azurite and Service Bus emulator** from GitHub Actions. Keep the required check name in sync with the workflow job name. The [live Azure workflow](.github/workflows/live-azure-servicebus-tests.yml) runs only on manual dispatch.

</details>

<details>
<summary>Run individual SQL, Storage, acceptance, and live Azure tests</summary>

### SQL integration tests

`MiniBus.Persistence.Sql.Tests` includes SQL Server-backed integration tests. They use Testcontainers by default when Podman is available, so developers do not need to provision a database manually.

For the Testcontainers path, check the following requirements.

- Podman must be running. On macOS, start the VM with `podman machine start`.
- On Apple Silicon, the engine must be able to run `linux/amd64` containers.
- The tests use the pinned SQL Server image `mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04` and set the container platform to `linux/amd64`.

On macOS, the [local integration runner](#run-local-integration-tests) discovers the Podman socket and configures Testcontainers for the command. Its full solution mode runs one project at a time to limit simultaneous SQL Server containers. If the test process is interrupted, check `podman ps -a` for leftover test containers because the Ryuk cleanup service is disabled.

To use an existing test database, set `MINIBUS_SQLSERVER_TEST_CONNECTION_STRING` in your environment. The tests create isolated `MiniBusTest_<guid>` schemas. When neither Podman nor a connection string is available, SQL integration tests skip.

```bash
dotnet test tests/MiniBus.Persistence.Sql.Tests --filter FullyQualifiedName~SqlServerIntegrationTests
```

### Azure Storage integration tests

`MiniBus.Persistence.AzureStorage.Tests` runs Blob Storage integration coverage through Testcontainers-backed Azurite when Podman is available. Set `MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING` to run the same integration coverage against an external Azure Storage account instead of starting Azurite. If neither Podman nor a live connection string is available, those integration tests skip with a clear reason.

### Reference solution acceptance tests

[Acceptance tests](tests/MiniBus.AcceptanceTests/README.md) cover the infrastructure-free workflow, SQL persistence and outbox dispatch, and delivery through the Service Bus emulator. Run `dotnet test tests/MiniBus.AcceptanceTests` for the project, or use [isolated runs](#isolated-runs) to require every local service test.

The emulator tests use the [Billing sample stack](samples/MiniBus.Samples.Billing.FunctionApp/README.md). Ordinary test runs [skip the emulator workflows](tests/MiniBus.AcceptanceTests/README.md#running-without-the-emulator) when the default broker is offline. The [local integration command](#run-local-integration-tests) requires them to pass.

### Live Azure Service Bus integration tests

The [live suite](tests/MiniBus.AzureServiceBus.IntegrationTests/README.md) requires a dedicated namespace with send, listen, and entity management rights. It creates temporary `minibus-live` entities and can incur Azure charges. Follow the test guide for setup and cleanup. Only enable the suite in a shell with `MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING` set to the dedicated test namespace.

```bash
MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS=true \
  dotnet test tests/MiniBus.AzureServiceBus.IntegrationTests --filter Category=LiveAzureServiceBus
```

</details>
