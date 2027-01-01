# MiniBus

MiniBus is a small Azure-native message-processing framework for .NET applications running on Azure Functions and Azure Service Bus. It mimics common patterns from similar message bus frameworks, but keeps the implementation intentionally compact and explicit.

The goal is to hide repetitive messaging infrastructure concerns while keeping business handlers simple, testable, and independent from Azure SDK and Azure Functions trigger types.

[Why MiniBus?](https://kipurane.github.io/MiniBus/why-minibus.html) Follow one order through an Inventory outage and compare synchronous checkout with durable messaging.

**Before deploying**, read the [architecture review and comparison with NServiceBus and MassTransit](docs/architecture-review.md). Check [SQL identity constraints](src/MiniBus.Persistence.Sql/README.md#identity-constraints) before choosing endpoint names and message IDs. The backlog separates [architecture follow-ups](openspec/backlog.md#architecture-review-follow-ups) from [earlier reliability fixes](openspec/backlog.md#production-reliability). Review [permanent failures and retry limits](src/MiniBus.AzureFunctions/README.md#permanent-failures-and-retry-limits) and [sensitive data settings](src/MiniBus.AzureFunctions/README.md#sensitive-data) before upgrading.

[Set up MiniBus on Windows with PowerShell](#windows-setup-in-powershell) · [Message terminology](GLOSSARY.md#message-terminology)

## Try the interactive showcase

[Follow two orders through Billing and Inventory](samples/MiniBus.Samples.Showcase/README.md). Simulate an Inventory outage, inspect the retries and recover one dead letter locally. The five-minute walkthrough uses the Service Bus emulator and requires no Azure account.

## What It Provides

- Transport-agnostic message contracts for commands, events, and generic messages.
- Invocation of explicitly registered handlers through dependency injection.
- Handler-facing `MiniBusContext` for metadata, headers, send, publish, and schedule operations.
- Azure Service Bus transport support for routed send, publish, and scheduled dispatch.
- Azure Functions isolated worker adapter for processing Service Bus trigger messages.
- Header mapping, message identity, correlation, and causation propagation.
- Basic recoverability with immediate retries, delayed retries, and dead-lettering.
- Minimal saga abstractions with explicit correlation and in-memory persistence for tests and samples.
- SQL Server/Azure SQL inbox, outbox, and saga persistence with connection-string setup, deterministic outbox replay ids, explicit schema scripts, and caller-provided `DbConnection` factory escape hatches.
- Azure Blob Storage payload persistence, claim-check/DataBus behavior for large messages, and optional audit blobs.
- Structured logs, OpenTelemetry-friendly processing traces, and provider-neutral processing/outbox metrics.
- [Dispatcher health metrics, alerts and dashboards](docs/monitoring/README.md).
- `MiniBus.Testing` helpers for direct handler and saga handler unit tests.
- Optional source-generated Azure Functions Service Bus trigger wrappers that delegate to `MiniBusProcessor`.

## Architecture

Azure Functions are treated as a thin transport adapter. Business handlers should not depend on `ServiceBusReceivedMessage`, `ServiceBusMessageActions`, Functions binding attributes, or Azure SDK transport details.

The [processor](src/MiniBus.AzureFunctions/Processing/MiniBusProcessor.cs) follows this path when a trigger supplies message actions.

1. Map headers and begin a processing attempt. With SQL and the inbox enabled, reserve the endpoint and logical message ID. Duplicates skip payload resolution, handlers and sagas.
2. Validate retry counters and claim-check metadata, resolve the contract, fetch any claim-checked payload and deserialize the message. Invoke registered handlers in sequence, then matching sagas.
3. Direct sends run when the handler calls the context. With the SQL outbox enabled, MiniBus collects outgoing operations and commits them with the inbox and SQL saga changes.
4. On success, write any configured audit record and complete the incoming message. Processing failures can trigger an immediate retry, scheduled retry, dead-lettering or propagation to the host.

An independent dispatcher can send committed outbox rows as soon as the SQL transaction commits. Inbound completion does not wait for the drain.

### Designing for duplicate delivery

**At-least-once delivery with effectively-once business processing** means a message can arrive more than once, yet the intended change happens once. For example, a dispatcher can crash after the broker accepts a payment command and send it again on restart. A successful retry should leave one charge.

- **Same message.** Enable the SQL inbox on each receiver and retain its records through the longest retry and manual recovery window. Once processing commits, MiniBus skips the handlers for that endpoint and logical message ID on redelivery. [Enlist handler SQL writes](src/MiniBus.Persistence.Sql/README.md#handler-sql-commands) so they commit or roll back with that record.
- **Same request, different messages.** Two HTTP submissions can produce different message IDs. Choose a stable key for one intended payment and [enforce uniqueness in the application transaction](src/MiniBus.Persistence.Sql/README.md#producer-idempotency).
- **External effects.** A MiniBus rollback cannot undo a separately committed transaction, an HTTP call or a Blob write. Reuse the payment key with a provider that supports idempotency. If the result is uncertain, reconcile it before retrying or [releasing a quarantined operation](docs/recover-outbox.md).

See [Scaling MiniBus on Azure](docs/scaling-on-azure.md) for hosting plans, concurrent deliveries, SQL outbox capacity and a load test plan.

## Projects

- [`src/MiniBus.Core`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Core): message contracts, handler APIs, context, serialization, routing, recoverability, saga abstractions, and persistence abstractions.
- [`src/MiniBus.AzureServiceBus`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.AzureServiceBus): Azure Service Bus routing, envelope creation, header mapping, dispatch, scheduling, and delayed retry scheduling.
- [`src/MiniBus.AzureFunctions`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.AzureFunctions): Azure Functions isolated worker processor and settlement integration.
- [`src/MiniBus.Persistence.Sql`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Persistence.Sql): SQL Server/Azure SQL inbox/outbox/saga persistence with connection-string registration, schema script packaging, and a `DbConnection` factory escape hatch.
- [`src/MiniBus.Persistence.AzureStorage`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Persistence.AzureStorage): Azure Blob Storage payload persistence, claim-check support, and audit blob writing.
- [`src/MiniBus.Tooling.Core`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Tooling.Core): provider-neutral operational tooling read models, filters, timeline fragments, and action contracts.
- [`src/MiniBus.Tooling.Sql`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Tooling.Sql): SQL-backed tooling readers for inbox, outbox, and saga state plus bounded outbox drain action integration.
- [`MiniBus.Tooling.AzureServiceBus`](src/MiniBus.Tooling.AzureServiceBus) provides broker inspection for the CLI and web UI, plus a separate [authorized recovery action](src/MiniBus.Tooling.AzureServiceBus/README.md#recover-one-dead-lettered-message) for operator hosts.
- [`src/MiniBus.Tooling.Cli`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Tooling.Cli): first command-line surface for local MiniBus troubleshooting over the tooling core.
- [`src/MiniBus.Tooling.Web`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Tooling.Web): packaged read-only ASP.NET Core Minimal API and React/TypeScript UI for local MiniBus troubleshooting.
- [`src/MiniBus.Testing`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Testing): lightweight direct handler and saga handler unit-testing helpers.
- [`src/MiniBus.AzureFunctions.SourceGenerators`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.AzureFunctions.SourceGenerators): optional source generators for thin Azure Functions Service Bus trigger wrappers.
- [`src/MiniBus.Analyzers`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Analyzers): optional Roslyn analyzers for common MiniBus configuration, routing, handler, and message contract mistakes.
- [`src/MiniBus.Templates`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Templates): `dotnet new` starters for the first Azure Functions + Azure Service Bus MiniBus project path.
- [`samples/MiniBus.Samples.Billing.FunctionApp`](https://github.com/kipurane/MiniBus/tree/main/samples/MiniBus.Samples.Billing.FunctionApp): emulator-runnable Billing Functions sample showing MiniBus registration, Service Bus trigger wrappers, handler code, routing, recoverability, saga setup, and an opt-in SQL-backed reliability path.
- [`MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp`](samples/MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp) drains the Billing outbox on a timer.
- [`samples/MiniBus.Samples.Inventory.FunctionApp`](https://github.com/kipurane/MiniBus/tree/main/samples/MiniBus.Samples.Inventory.FunctionApp): sibling Inventory endpoint for the emulator-backed Billing workflow.
- [`samples/MiniBus.Samples.AppHost`](https://github.com/kipurane/MiniBus/tree/main/samples/MiniBus.Samples.AppHost): Aspire AppHost that composes the local Billing, Inventory, Billing outbox dispatcher, and Tooling Web projects with shared emulator, SQL, and Functions settings.
- [`tests/MiniBus.AcceptanceTests`](https://github.com/kipurane/MiniBus/tree/main/tests/MiniBus.AcceptanceTests) and `tests/*`: unit, integration, and acceptance tests for core behavior, transport, Functions processing, SQL persistence, Azure Storage persistence, and reference solution composition.

## Golden Path

The first reusable project starter creates a complete Azure Functions isolated-worker host with manual Service Bus trigger code, MiniBus registration, starter contracts, one handler, routes, recoverability defaults, and generated-project notes:

```bash
dotnet new install MiniBus.Templates
dotnet new minibus-functionapp -n Contoso.Orders.FunctionApp
```

MiniBus package publishing is still a local workflow step in this repository. To inspect the template package before publication, pack it and install the generated `.nupkg`:

```bash
dotnet pack src/MiniBus.Templates/MiniBus.Templates.csproj -c Release
dotnet new install artifacts/packages/MiniBus.Templates.0.1.0-preview.1.nupkg
```

The template keeps Azure Service Bus credentials, queues, topics, subscriptions, deployment, and SQL reliability wiring application-owned. The manual setup path below remains useful when you want to assemble the registration yourself or study the underlying pieces.

See [`src/MiniBus.Templates`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Templates) for template package details and generated-project scope.

For an early Azure Functions + Azure Service Bus application, start with the package set that matches the runtime you want:

```bash
dotnet add package MiniBus.Core
dotnet add package MiniBus.AzureServiceBus
dotnet add package MiniBus.AzureFunctions
dotnet add package MiniBus.Persistence.Sql
dotnet add package MiniBus.Persistence.AzureStorage
dotnet add package MiniBus.Testing
# Optional: generates thin Azure Functions Service Bus trigger wrappers
dotnet add package MiniBus.AzureFunctions.SourceGenerators
# Optional: compile-time guidance for common MiniBus mistakes
dotnet add package MiniBus.Analyzers
```

At the moment these packages are prepared for local pack verification; publishing to NuGet is still a project workflow step, not something this repository does automatically.

## Upgrade Notes

The unreleased saga reliability work changes the public `ISagaPersistence` contract: `SaveAsync` and `CompleteAsync` now require a non-null `string version` token instead of accepting `string?`. Custom saga persistence providers must update their implementations to require the opaque token returned by `LoadAsync`, reject missing or malformed tokens with `ArgumentException`, and use `SagaPersistenceException` for stale or missing saga state. Direct callers that previously passed `null` for blind updates must load the saga first and pass the returned version token.

This is a breaking API change. It should be released in a breaking release line: a clearly called-out preview release while MiniBus remains pre-1.0, or a major version if MiniBus has reached 1.0 or later.

## Endpoint setup

1. Define message contracts with `ICommand`, `IEvent`, or `IMessage`.
2. Register the serializer and each handler explicitly, for example `services.AddSingleton<IMessageSerializer, SystemTextJsonMessageSerializer>()` and `services.AddTransient<IHandleMessages<CreateInvoice>, CreateInvoiceHandler>()`. A resolved message without a matching handler or saga can complete without executing business code.
3. Register `AddMiniBusAzureFunctions` with endpoint, recoverability, and saga options. Opt into [startup validation](src/MiniBus.AzureFunctions/README.md#validate-endpoint-configuration-at-startup) to check local consumers, triggers, retries, identities, SQL schema and dispatch ownership.
4. Register Azure Service Bus routes, `AzureServiceBusMessageFactory`, `AzureServiceBusTransportDispatcher`, `ServiceBusClient` and `IAzureServiceBusSender`. The Functions adapter registers the delayed retry scheduler. Event consumers using delayed retries must [map an endpoint-owned retry queue](src/MiniBus.AzureServiceBus/README.md#delayed-retry-queues).
5. Add manual Azure Functions wrappers or opt into generated wrappers with assembly-level trigger declarations. When passing `ServiceBusMessageActions`, [disable automatic completion](https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-service-bus-trigger). The [generated wrappers](src/MiniBus.AzureFunctions/README.md#generated-wrappers) and starter template set this explicitly.
6. Apply every script in `src/MiniBus.Persistence.Sql/Schema/` in filename order, then register `AddMiniBusSqlPersistence` if the endpoint needs SQL inbox/outbox/saga persistence.
7. If using the SQL outbox, [register the dispatch interface](#sql-persistence) and run a timer, worker or hosted dispatcher. Otherwise committed messages remain pending.
8. Optionally register Azure Blob payload persistence, claim-check behavior, and audit blob writing.
9. Configure logging, `ActivitySource` listeners, or metrics exporters in the host application. MiniBus emits provider-neutral diagnostics and does not require a specific observability SDK.
10. Unit test handlers and saga handlers directly with `MiniBus.Testing`. Use [`MiniBus.AzureFunctions.Testing`](src/MiniBus.AzureFunctions.Testing/README.md) for processor retries, duplicate deliveries, settlement and ordered saga tests. Verify real infrastructure separately.

Manual Azure Functions wrappers remain supported and easy to debug. Source-generated wrappers are optional developer tooling for queue and topic/subscription triggers; see [`src/MiniBus.AzureFunctions`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.AzureFunctions) and [`src/MiniBus.AzureFunctions.SourceGenerators`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.AzureFunctions.SourceGenerators) for the wrapper shapes. [`src/MiniBus.Analyzers`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Analyzers) provides optional compile-time guidance for high-signal MiniBus handler, message contract, routing, Azure Functions setup, and saga configuration mistakes; the first project template includes it by default, while manually assembled applications can opt in. Live Azure Service Bus integration coverage is available through an explicit opt-in against a caller-managed test namespace. Use the [Azure Bicep reference](infra/README.md) to provision Billing or an isolated benchmark.

The [`Billing sample`](https://github.com/kipurane/MiniBus/tree/main/samples/MiniBus.Samples.Billing.FunctionApp) keeps the first emulator loop lightweight, then shows the SQL-backed reliability increment separately: SQL schema application, opt-in SQL persistence registration for inbox/outbox/saga state, and application-owned outbox draining through `SqlMiniBusOutboxDispatcher`. The [`Inventory sample`](https://github.com/kipurane/MiniBus/tree/main/samples/MiniBus.Samples.Inventory.FunctionApp) is the sibling endpoint in the same local workflow.

For the full local reference stack, [`MiniBus.Samples.AppHost`](https://github.com/kipurane/MiniBus/tree/main/samples/MiniBus.Samples.AppHost) uses Aspire to run SQL Server, Azurite, the Azure Service Bus emulator, the Billing Function App, Inventory Function App, Billing outbox dispatcher Function App, and `MiniBus.Tooling.Web` with one shared set of local settings. Stop any manually started compose stack first, then run:

```bash
ACCEPT_EULA=Y dotnet run --project samples/MiniBus.Samples.AppHost/MiniBus.Samples.AppHost.csproj
```

The AppHost runs the idempotent MiniBus SQL schema applier before the Billing Function App, Billing outbox dispatcher, and `MiniBus.Tooling.Web` start. After those resources are running, seed the workflow.

## Windows setup in PowerShell

### Build and test without containers

On Windows 11 x64, open PowerShell with [WinGet](https://learn.microsoft.com/windows/package-manager/winget/) available. Install any missing tools. Run each command separately and resolve failures before continuing.

```powershell
winget install --exact --id Git.Git
winget install --exact --id Microsoft.DotNet.SDK.10
winget install --exact --id Python.Python.3.12
winget install --exact --id OpenJS.NodeJS.LTS
```

Open a new PowerShell window so it picks up PATH changes. From a writable parent directory, clone the repository. For an existing checkout, start at the repository root and skip these two commands.

```powershell
git clone https://github.com/kipurane/MiniBus.git
Set-Location MiniBus
```

Run the remaining steps from the repository root. Check that the [SDK selected by global.json](global.json) resolves, Python reports 3.12 and Node and npm are available. Windows CI uses Node 24. If Python opens the Microsoft Store, check PATH and the Windows app execution aliases.

```powershell
dotnet --version
python --version
node --version
npm.cmd --version
python eng/verify.py quick
```

Expect a successful solution restore and build, runner and offline .NET tests, and client install, tests and build. For a build alone, run `dotnet build MiniBus.sln`. Neither path requires Azure credentials.

### Configure Podman and run integration tests

For local services, enable hardware virtualization and check the [Podman prerequisites for Windows](https://podman-desktop.io/docs/installation/windows-install/installing-podman-with-podman-desktop/). If WSL is missing, run the following in an administrator PowerShell window and restart Windows when prompted.

```powershell
wsl --install --no-distribution
```

Update WSL and install Podman, Podman Desktop for Compose setup and Azure Functions Core Tools v4 for Aspire. Select the WSL 2 provider when prompted.

```powershell
wsl --update
winget install --exact --id RedHat.Podman
winget install --exact --id RedHat.Podman-Desktop
winget install --exact --id Microsoft.Azure.FunctionsCoreTools
```

Open a fresh, regular PowerShell session in the checkout. Run `podman machine list`. On a fresh installation with no machines, create and start the default Linux machine.

```powershell
podman machine init
podman machine start
```

If you already have a default machine, skip initialization and run `podman machine start` only if it is stopped. In Podman Desktop, open **Settings → Resources** and choose **Setup** on the [Compose tile](https://podman-desktop.io/docs/compose/setting-up-compose) if needed. Reopen PowerShell at the repository root to refresh PATH. Expect a running machine, a Linux host, a Compose version and a 4.x Functions version.

```powershell
podman machine list
podman info --format '{{.Host.OS}}'
podman compose version
func --version
```

Verification and the Windows AppHost default to Podman. For Docker, set `$env:MINIBUS_CONTAINER_RUNTIME = 'docker'` for verification and `$env:ASPIRE_CONTAINER_RUNTIME = 'docker'` for direct AppHost launches. Continue only if you accept the SQL Server and Service Bus emulator license terms. Keep these settings in this session only.

```powershell
$env:ACCEPT_EULA = 'Y'
python eng/verify.py preflight
```

Read **Isolated integration** even if preflight exits zero. Resolve blockers for that mode before running the next command. Busy default ports can stay in use.

```powershell
python eng/verify.py integration --isolated
```

Check that all required SQL Server, Azurite and emulator cases passed without skips and [isolated cleanup](#isolated-runs) succeeded. Leave unrelated services running.

### Start the Aspire sample

In the same session, check **Aspire launch** in the preflight report. If default ports are busy, skip the interactive steps and use the isolated command below. When **Aspire launch** is ready, trust the local development certificate for the HTTPS dashboard and start the AppHost only if you accept the container terms above. The launch profile also sets `ACCEPT_EULA=Y`.

```powershell
dotnet dev-certs https --trust
dotnet run --project samples/MiniBus.Samples.AppHost/MiniBus.Samples.AppHost.csproj
```

Open the dashboard URL printed by the AppHost. Wait for SQL Server, Azurite and the emulator to run, `billing-sql-schema-apply` to complete and all three Functions hosts and Tooling Web to start.

To seed one invoice while the sample runs on default ports, open a second PowerShell window at the repository root. Clear the connection override in that window so the seed uses the local emulator.

```powershell
Remove-Item Env:ServiceBus -ErrorAction SilentlyContinue
dotnet samples/MiniBus.Samples.Billing.FunctionApp/bin/Debug/net10.0/MiniBus.Samples.Billing.FunctionApp.dll --seed
```

Look for `Seeded CreateInvoice` and the invoice ID. In the AppHost window, press Ctrl+C and wait for shutdown.

**If ports are busy**, check that **Isolated Aspire** is ready. In the original session with the license setting, run the automated workflow on free ports. It starts its own stack, seeds Billing, checks Inventory and shuts down.

```powershell
python eng/verify.py aspire
```

## SQL Persistence

NuGet restores the SQL deployment scripts under `contentFiles/any/any/Schema/` with build action `None`.

[`MiniBus.Persistence.Sql`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Persistence.Sql) provides the inbox/outbox contracts, SQL saga persistence, schema scripts, persistence session, outbox store, and dispatcher. The common SQL Server/Azure SQL setup path uses a connection string:

```csharp
services.AddMiniBusSqlPersistence(
    connectionString,
    options =>
    {
        options.DispatcherBatchSize = 100;
        options.OutboxClaimLeaseDuration = TimeSpan.FromMinutes(5);
        options.SagaTableName = "Sagas";
    });
```

Run the scripts in `src/MiniBus.Persistence.Sql/Schema/` against the target database in filename order before enabling the package. MiniBus ships explicit SQL scripts instead of applying runtime migrations; applications should apply those scripts through their normal database deployment flow. The packaged scripts target the default `MiniBus` schema and table names. If an application configures custom SQL schema or table names, it must adapt the scripts until MiniBus grows an intentional script-generation story.

When SQL persistence is registered, MiniBus also registers SQL-backed `ISagaPersistence`. Saga data is stored in the configured saga table by saga data type and correlation id, with the serialized saga data, completion flag, completion timestamp, and SQL Server rowversion metadata. Saves and completions use optimistic concurrency; stale updates fail with `SagaPersistenceException` so normal message recoverability can retry or escalate the processing attempt.

During SQL-backed message processing, saga state changes use the active SQL persistence session. The inbox record, captured outbox operations, and saga mutations commit or roll back as one SQL transaction. Duplicate inbox messages skip handlers and sagas, and a failed SQL commit leaves retry processing to observe the previous saga state.

SQL saga persistence uses the configured MiniBus serializer for saga data. Keep saga data focused on workflow state rather than large document payloads, and treat data type renames as application-owned data migrations because stored rows are keyed by the saga data type identity.

`MiniBus.Outbox` stores a deterministic outgoing message ID for each captured operation. A crash between broker acceptance and the SQL status update can cause replay with the same ID. The `002-outbox-outgoing-message-id.sql` migration uses row IDs for legacy data because the original capture sequence is unavailable.

Stop processors, writers and dispatchers and apply all scripts in order through `007-producer-keys.sql` before upgrading. Failed operations now back off independently and enter quarantine after ten attempts by default. See [retries and quarantine](src/MiniBus.Persistence.Sql/README.md#retries-and-quarantine) for configuration and monitoring. Use the [restricted recovery procedure](docs/recover-outbox.md) to release one repaired operation.

In the dispatching host, register the configured transport under the interface that the SQL dispatcher resolves. The [Billing sample](samples/MiniBus.Samples.Billing.FunctionApp/MiniBusFunctionAppConfiguration.cs) shows the full registration.

```csharp
services.AddSingleton<IMiniBusOutboxDispatcher>(provider =>
    provider.GetRequiredService<AzureServiceBusTransportDispatcher>());
```

SQL dispatch defaults to one operation at a time. For independent messages and thread-safe dependencies, set `DispatcherMaxConcurrency` to a positive limit per batch. See [dispatch sizing](docs/scaling-on-azure.md#size-the-outbox-dispatcher).

Outbox claims use `OutboxClaimLeaseDuration` to recover from crashed dispatchers. Measure the time to finish a whole batch. If a lease expires while a worker is still sending, another worker can claim the same operation. Monitor oldest pending age as well as dispatch counts. See [SQL outbox operating limits](src/MiniBus.Persistence.Sql/README.md#operating-limits).

Applications that need custom connection ownership can still provide a concrete SQL connection factory:

```csharp
services.AddMiniBusSqlPersistence(options =>
{
    options.ConnectionFactory = () => CreateSqlConnection();
    options.DispatcherBatchSize = 100;
});
```

The normal Azure Functions path lets MiniBus own the SQL transaction for inbox, outbox, and saga-state commits. Applications that need business data and MiniBus persistence in one SQL transaction can use the advanced `SqlMiniBusPersistenceSessionFactory.CreateForTransaction(DbConnection, DbTransaction)` API with an open connection and active transaction. In that mode MiniBus writes its inbox/outbox state and session-bound saga state inside the caller-owned transaction, but the application remains responsible for commit, rollback, and disposal.

Outbox dispatch is intentionally separate from handler execution. Manual dispatch is the default, using `SqlMiniBusOutboxDispatcher.DispatchPendingAsync` from an application-owned timer, worker, or external dispatcher process. `DispatchPendingAsync(CancellationToken)` dispatches one SQL batch; dispatcher workers can call `DispatchPendingBatchesAsync(maxBatches, cancellationToken)` when they want a bounded multi-batch drain. Single-process hosts that want automatic draining can opt in to the hosted dispatcher:

```csharp
services
    .AddMiniBusSqlPersistence(connectionString)
    .AddMiniBusSqlHostedOutboxDispatch(options =>
    {
        options.PollInterval = TimeSpan.FromSeconds(5);
        options.MaxBatchesPerCycle = 10;
        options.FailureBackoff = TimeSpan.FromSeconds(30);
        options.DrainOnStartup = true;
    });
```

Hosted dispatch wakes best-effort after successful MiniBus-owned SQL commits, polls for work otherwise, and uses the same claim-lease and at-least-once dispatch semantics as the manual dispatcher. Application-owned SQL transactions are still discovered through polling because MiniBus does not own the outer transaction commit moment.

Advanced hosts can register a custom `ISqlMiniBusOutboxDispatchSignal` before enabling hosted dispatch when they need to coordinate the in-process wake-up path themselves.

For Azure Functions, treat hosted dispatch, timer-triggered dispatch, and separate dispatcher apps as hosting choices over the same `SqlMiniBusOutboxDispatcher`. Same-process hosted dispatch gets the built-in best-effort wake-up; separate dispatcher apps discover work through timer or polling cadence. The [`MiniBus.Persistence.Sql` README](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Persistence.Sql) has the detailed decision guide.

Cleanup is explicit and retention-based:

```csharp
services.AddMiniBusSqlPersistence(
    connectionString,
    options =>
    {
        options.InboxRetention = TimeSpan.FromDays(30);
        options.DispatchedOutboxRetention = TimeSpan.FromDays(7);
        options.CleanupBatchSize = 1000;
    });
```

Schedule `ISqlMiniBusOutboxStore.CleanupAsync` explicitly. Keep inbox entries through the redelivery and replay window. [Preview cleanup](src/MiniBus.Persistence.Sql/README.md#preview-and-run-cleanup) before maintenance. The SQL store preserves all undispatched work. Leave `FailedOutboxRetention` unset until every cleanup job has upgraded.

### Stable message identities

Assign durable contract names in each endpoint's MiniBus registration:

```csharp
services.AddMiniBusAzureFunctions(options =>
{
    options.MessageIdentities.Map<CreateInvoice>(
        "billing.create-invoice", "Old.Contracts.CreateInvoice, Old.Contracts");
});
```

Primary names and aliases are case-sensitive. Choose names that remain unchanged when CLR types or assemblies move. The first name is written for new messages; aliases are accepted when reading older messages. Unregistered contracts retain assembly-qualified names. Configure the same mappings in consumers, producers, and any separately hosted outbox dispatcher.

#### Upgrading a contract

1. **Capture old inputs.** Save sanitized examples of queued bodies and headers, pending outbox rows and active saga data before upgrading. Keep the bytes fixed in tests. Check business values as well as successful deserialization. A renamed property can silently become zero or null. See the [compatibility fixtures](tests/MiniBus.AcceptanceTests/ContractCompatibilityTests.cs).
2. **Deploy readers first.** Teach consumers and dispatchers both names and payload shapes while producers still write the old format. Include scheduled messages, retries and subscription filters. Outbox replay preserves stored bytes and existing message type headers. Verify the old rows reach the intended handler before switching producers.
3. **Keep a rollback path.** Stop new-format writes first. Roll readers back only to a version that can process everything already emitted and read any updated saga state. Otherwise keep compatible readers running while you drain or migrate the data. Retain aliases through the longest queue, schedule, retry, outbox, quarantine and dead-letter replay window.

An alias selects a CLR type. If `quantity` changes from an object to an integer, register a separate legacy contract and map its units explicitly in a handler, or use a version-aware `IMessageSerializer`. Give incompatible new messages a distinct identity. Test both formats and reject ambiguous conversions. For messages already sharing one identity, the reader must distinguish the shapes before binding them.

SQL saga lookup uses the assembly-qualified data type and correlation ID. Message aliases cannot redirect that lookup. Keep the key stable or pause writers, back up the rows and migrate the type key and JSON together. Check for key collisions, preserve IDs and completion state, then reload with fresh version tokens and verify a follow-up before resuming. Rehearse the reverse migration before deploying if old code must resume those sagas.

#### Rolling upgrades and rollback

1. Back up SQL and verify both revisions against a restored copy. Apply required MiniBus scripts in filename order after checking their migration notes. Check locking and old-worker compatibility separately for each migration. Expand application tables first with nullable columns or compatible defaults. Keep existing columns and explicit insert lists.
2. Deploy compatible readers and dispatchers, then canary the new writer. Keep endpoint name, message IDs, wire identity and saga keys stable. While revisions overlap, check pending and quarantined rows, settlement failures, duplicate business effects and progress on existing sagas.
3. If checks fail, stop new writers and wait for in-flight transactions. Inspect pending, scheduled and failed work. If the previous version can consume all of it, restore the previous workers and dispatchers against the expanded database. Verify drain and reconcile invoice effects and saga totals before restoring traffic.
4. A required field, changed units, a dropped column or a saga field an old writer would erase can prevent rollback. Keep compatible workers available to drain or migrate incompatible state. Defer destructive schema changes until the rollback and replay windows close.

The [rolling upgrade rehearsal](tests/MiniBus.AcceptanceTests/README.md#rolling-upgrades) checks two independently versioned worker assemblies on the same MiniBus runtime. Run its offline saga key check first. Even an assembly version change alone can break lookup. Repeat it with your actual contracts and migrations before rollout.

### Verification command

From the repository root, run `python3 eng/verify.py quick` for the solution and client checks. Use Python 3.8+, the repository .NET SDK and Node.js 24. Run `python3 eng/verify.py --help` for all modes.

| Mode | Checks |
| --- | --- |
| `preflight` | [Report prerequisites](#run-local-integration-tests) without starting services. A completed report can show blockers and exit zero. |
| `quick` | Restore, build, run offline tests and build the client. Select `quick solution`, `quick dotnet` or `quick client` for one job. |
| `integration` | Require SQL Server, Azurite and emulator tests. Add [`--isolated`](#isolated-runs) alongside running consumers or `--solution` for the entire solution. Both flags can be combined. |
| `aspire` | Run the [isolated Billing and Inventory workflow](samples/MiniBus.Samples.AppHost/README.md#automated-verification). |
| `release` | Verify clean and incremental packages, consumers and published assets. |
| `audit` | Run [dependency audits](#dependency-audits) for NuGet and npm. Select `audit nuget` or `audit npm` for one ecosystem. |
| `full` | Run the preceding modes in order, using isolated integration. Stop on the first nonzero exit. |
| `sql` | Run [focused SQL verification](#focused-sql-verification) with optional `--filter`. |
| `browser` | [Check the packaged Web app](#packaged-browser-check) with Chrome and an already running local emulator. |

Full requires all stage prerequisites, including the container runtime, Functions Core Tools and network access. If you accept the SQL Server and Service Bus emulator license terms, run `ACCEPT_EULA=Y python3 eng/verify.py full`. The isolated runners remove their own services. All modes disable live Azure even when the shell has live credentials. Use the [separate opt-in command](tests/MiniBus.AzureServiceBus.IntegrationTests/README.md) for a dedicated namespace.

Set `MINIBUS_VERIFICATION_REPORT` to collect [verification reports](#verification-reports) for any mode, including quick. Full and combined audit produce a consolidated summary.

To keep a local log, prefix a command with `python3 eng/run_logged.py <new-log-file>`. The wrapper runs from the repository root, captures both output streams, prints the last 20 lines and returns the command’s exit status. Use a fresh private path outside source control. Logs can contain sensitive output. This POSIX shell example stops after a failed quick check.

```bash
logs=$(mktemp -d)
python3 eng/run_logged.py "$logs/quick.log" python3 eng/verify.py quick &&
  python3 eng/run_logged.py "$logs/release.log" python3 eng/verify.py release
```

Ripgrep searches the tooling client sources by default. To inspect its generated bundle explicitly, use `rg --no-ignore 'pattern' src/MiniBus.Tooling.Web/wwwroot`.

### Focused SQL verification

Use this for SQL persistence, tooling and SQL-backed acceptance regressions. With .NET, Podman or Docker and Compose available, run the following if you accept the SQL Server license terms.

```bash
ACCEPT_EULA=Y python3 eng/verify.py sql
ACCEPT_EULA=Y python3 eng/verify.py sql --filter Cleanup_
```

The optional filter matches a case-insensitive literal substring of a fully qualified test name. Use a fixture name such as `SqlMiniBusToolingReaderIntegrationTests` for one suite. An empty or unmatched filter fails before starting SQL. Missing, skipped or failed selected tests fail the command.

The runner starts only SQL Server on a free loopback port, ignores inherited database targets, runs matching fixtures serially and removes its Compose project. Set `MINIBUS_CONTAINER_RUNTIME=docker` to use Docker. Use [verification reports](#verification-reports) for counts, exclusions and cleanup. The broader integration and full checks still cover Azurite and broker delivery.

### Pull request checks

For pull requests, merge groups and pushes to `main`, [the change filter](.github/workflows/changes.yml) skips build, test, package and audit jobs when only Markdown, OpenSpec or GitHub Pages files change. The workflows still report skipped jobs so the required integration check can resolve. Changes to `src/MiniBus.AzureFunctions.Testing/README.md` still run the usual checks because release verification executes its C# example. Changes to `docs/recover-outbox.sql` also run the checks. Manual and scheduled runs bypass the filter.

The [verification workflow](.github/workflows/verify.yml) runs four independent jobs on pull requests, merge groups, pushes to `main` and manual dispatch. No job needs service credentials, a container runtime or license acceptance.

Run `python3 eng/verify.py quick solution` for restore, build, Python runner checks and serial .NET tests with the offline filter.

The filter excludes the local service fixtures in [the integration runner](eng/run-integration.py) and the `LiveAzureServiceBus` category. Unit and direct delivery tests in the same projects still run. Register new local service fixtures in `SUITES` to keep the infrastructure-free and integration runs in sync.

On Windows, use `python eng/verify.py` in PowerShell with the same stage arguments. The Windows job runs `python eng/verify.py quick` with Python 3.12, .NET 10 and Node.js 24. It includes portable runner tests, offline .NET tests and the client build. Unix wrapper and signal fixtures run on Ubuntu. Use `quick dotnet` for the .NET subset.

Windows defaults to Podman with Linux containers. Run `python eng/verify.py preflight` before using services. Prefer `integration --isolated` alongside active consumers. On Windows, shared Podman tests use the [default machine’s named pipe](https://podman-desktop.io/docs/migrating-from-docker/using-the-docker_host-environment-variable) for Testcontainers. If the pipe cannot be discovered, use isolated integration or check the default machine. Shared Billing on Windows requires `MSSQL_SA_PASSWORD` in the session because the runner cannot verify POSIX file permissions there. Keep the same password when reusing that stack. License acceptance and the [isolated run prerequisites](#isolated-runs) still apply. Use Ctrl+C to allow teardown to finish. Force-closing the console can leave container resources behind.

The solution checks look for Bicep on PATH, then in the Azure CLI configuration directory under `bin` (defaults to `~/.azure/bin`). Install with `az bicep install`. Missing Bicep skips template compilation locally. Set `MINIBUS_REQUIRE_BICEP=1` to fail instead, as the Ubuntu solution job does.

On its clean Ubuntu worker, CI adds `--check-emulator-skips` after `quick solution`. This [offline check](tests/MiniBus.AcceptanceTests/README.md#running-without-the-emulator) requires port 5672 to be unavailable.

Run `python3 eng/verify.py quick client` for the locked npm install, React DOM tests, TypeScript check and Vite build in `src/MiniBus.Tooling.Web/ClientApp`. The bundle goes to `../wwwroot` relative to the client.

Run the Release package job from the repository root with Git, Python 3, Node.js 24 on `PATH` and a stable .NET 10 SDK. The check selects the latest installed .NET 10 feature band in its temporary copy and prints both versions.

```bash
python3 eng/verify.py release
```

The check copies tracked working files into a temporary directory, times clean and incremental solution packs, runs the installed CLI and builds a generated Function App against the clean packages. It runs the [processor harness example](src/MiniBus.AzureFunctions.Testing/README.md#redeliver-a-committed-message) from the packaged README in a fresh .NET 10 xUnit project. The example must run and pass, and the restored harness, Functions, Service Bus and Core archives must match the clean packages byte for byte.

The check changes the client in that copy to verify packaged assets and published HTML. It also checks that the verifier rejects missing, extra and stale assets and that a real pack fails on a mismatched React dependency without rewriting the lockfile. Timings include restore and depend on local caches.

Web pack and publish run `npm ci` before Vite, replacing any existing `ClientApp/node_modules`. CI caches npm downloads by lockfile. Ordinary .NET builds still use the checked-in assets.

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

### Dependency audits

The [dependency workflow](.github/workflows/audit.yml) runs on pull requests, merge groups, manual dispatch and Mondays at 05:17 UTC. **High and critical findings fail the affected job.** Lower severities are reported for review. Check the package name, resolved version, severity and advisory links in the job log. Update the affected dependency or its parent and rerun the check. A failed advisory lookup also fails the job.

Run the checks from the repository root with Python 3, the repository SDK, Node.js 24 and access to NuGet and npm.

```bash
python3 eng/verify.py audit nuget
python3 eng/verify.py audit npm
```

The [NuGet audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) forces solution restore and checks direct and transitive packages. Aspire selects its Dashboard for the SDK host. CI checks the Linux x64 package on every run. The macOS ARM64 audit runs on Mondays and when you select **Include the macOS ARM64 NuGet audit** under **Run workflow**. Pull requests and merge groups skip it. To verify a specific host locally, append `--expected-rid linux-x64` or `--expected-rid osx-arm64` to the NuGet command. This checks the resolved platform without changing it.

The npm check reads the tooling client's lockfile, including transitive, development and optional dependencies. It requires no install. Run `python3 eng/test_audit_dependencies.py` for offline policy tests.

### Packaged browser check

Run `python3 eng/verify.py browser` with Google Chrome installed, Node.js 24 and the Billing Service Bus emulator listening on loopback ports 5672 and 5300. Run `python3 eng/verify.py preflight` first to check the emulator. This command uses an existing instance and never starts containers or accepts licenses. The integration workflow runs it after the required suites and before Compose teardown. It stays separate from `full` because that command tears down its isolated emulator after integration.

The check packs Tooling Web, extracts its assembly and assets into a temporary host with matching Release dependencies and drives headless Chrome through Playwright. It verifies the missing-setting error, then creates a uniquely named emulator queue and dead-letters two synthetic messages. Repeated peeks must preserve the metadata, respect the limit and highlight only the exact match. An independent receiver checks that both messages remain available while the host is running. The check deletes its own queue, closes its hosts and removes its workspace. It can run alongside sample consumers. Missing prerequisites fail the command.

### Run local integration tests

Run `./eng/test-integration.sh --preflight` from the repository root to check integration and [Aspire](samples/MiniBus.Samples.AppHost/README.md) prerequisites. It inspects the local runtime, container identity, published ports, health where available, current emulator startup logs and TCP listeners. It starts no services or tests and suppresses raw probe output. A completed report exits zero even when it finds blockers.

- **Ready** means the command can attempt startup or reuse the indicated services. Image pulls, database queries and application behavior remain unverified.
- **Blocked** means a prerequisite is missing or a port is unavailable. The integration command requires Billing before any fixture runs. Check unidentified listeners before stopping anything. Billing Compose and Aspire need the same six infrastructure ports, and ports 7071 and 7072 can indicate competing message consumers.
- **Skipped** applies to live Azure tests, which this runner always disables.

Preflight defaults to Podman on Windows, macOS and Linux. Set `MINIBUS_CONTAINER_RUNTIME=docker` for Docker. Read the results for the command you plan to run. The overall JSON outcome can be blocked even when your mode is ready.

| Command | Preflight result |
| --- | --- |
| `integration` | Shared Billing suite results. Active sample consumers can take messages from these tests. |
| Manual AppHost launch | **Aspire launch** checks the default HTTPS profile and fixed ports. |
| `integration --isolated` | **Isolated integration** checks the runtime API, Compose and a positive Billing readiness timeout. |
| `aspire` | **Isolated Aspire** checks the runtime CLI and Functions Core Tools. |

Both isolated modes used by `full` require Python, the selected .NET SDK and `ACCEPT_EULA=Y` if you accept the container terms. Preflight briefly binds and releases each mode’s loopback ports. Existing default-port listeners can stay running. Recheck before startup because port availability can change.

Install Python 3.8+, the repository's .NET SDK and a Compose provider. Start your container runtime. On macOS use `podman machine start` if the machine is stopped.

#### Isolated runs

To keep a developer stack and its Functions consumers running, use a fresh Compose project. If you accept the Service Bus emulator and SQL Server terms, run

```bash
ACCEPT_EULA=Y ./eng/test-integration.sh --isolated
```

Add `--solution` to run the full solution serially. The runner allocates six loopback ports, verifies container mappings, health and emulator topology, then directs every local integration fixture to the project's SQL Server, Azurite and emulator. It ignores external test settings and disables live Azure. Default port conflicts in preflight do not block this mode.

The runner removes its project on success, failure, Ctrl+C or SIGTERM. If cleanup fails or the process is forcibly killed, inspect the printed `minibus-test-…` project name and remove only its containers and networks. See [AppHost port settings](samples/MiniBus.Samples.AppHost/README.md#port-overrides) for manual Aspire launches.

##### Verify Docker Desktop isolation on Windows

Use PowerShell with Docker Desktop set to Linux containers and the shared Billing Compose stack already healthy on its default ports. Leave the existing services running. If you accept the SQL Server and Service Bus emulator terms, run this from the repository root in a fresh PowerShell session.

```powershell
$env:MINIBUS_CONTAINER_RUNTIME = 'docker'
$env:ACCEPT_EULA = 'Y'
python eng/verify.py preflight
# Continue only if the output says "Isolated integration ready".
$env:MINIBUS_VERIFICATION_REPORT = Join-Path $env:TEMP "minibus-$([guid]::NewGuid())/report.json"
git rev-parse HEAD
docker version
python eng/verify.py integration --isolated --verify-desktop
if ($LASTEXITCODE -ne 0) { throw 'Desktop integration failed' }
Get-Content $env:MINIBUS_VERIFICATION_REPORT
```

Record Windows and Docker Desktop versions, revision and report. Require a passed Docker Desktop baseline, all five local fixtures passing with zero skips, and passed cleanup. Other tests and live Azure are excluded. The runner checks shared container IDs, start times, ports, health and emulator topology before and after the run. After Compose teardown it checks for remaining project-labelled containers (including stopped ones), networks and volumes. An unavailable probe fails the check. These snapshots cannot detect a transient outage between probes.

For the running reference workflow, use [isolated Aspire verification](samples/MiniBus.Samples.AppHost/README.md#automated-verification). It builds the AppHost, seeds one invoice and checks SQL state and Inventory handling.

#### Shared runs

Stop the Billing and Inventory Function hosts so they cannot consume test messages.

From the repository root, if you accept the Service Bus emulator and SQL Server container terms, run

```bash
ACCEPT_EULA=Y ./eng/test-integration.sh
```

The command checks the Podman API and starts the Billing Compose stack if needed. It waits for the current emulator startup to load the topology and for local ports 5672, 5300, 14333 and 10000 to respond. Set `MINIBUS_BILLING_EMULATOR_TIMEOUT_SECONDS` to change the 180-second readiness timeout.

It runs the emulator and SQL-backed acceptance tests, SQL persistence, SQL tooling and Azure Storage integration fixtures in sequence. It uses local Testcontainers for the standalone SQL and Azurite fixtures and ignores external test connection strings. Missing reports, missing cases, skips and failures all fail the command. Live Azure tests stay off.

For the full solution, use `./eng/test-integration.sh --solution`. It runs `dotnet test MiniBus.sln -m:1` with the same local setup and checks the test reports for every required local case. The live Azure tests remain disabled. Run only one command at a time so broker consumers do not compete.

The stack stays running. Run `./eng/test-integration.sh` to reuse it. To stop the sample services, run

```bash
podman compose -f samples/MiniBus.Samples.Billing.FunctionApp/servicebus-emulator/compose.yaml stop
```

Run `python3 eng/test_integration_runner.py` for offline checks of the runner itself.

### Integration CI

The [integration workflow](.github/workflows/integration.yml) runs on pull requests, merge groups, pushes to `main` and manual dispatch. It uses the same command and required test list as local verification. On Ubuntu it selects Docker Compose with `MINIBUS_CONTAINER_RUNTIME=docker` and removes the Billing stack after the run. Local verification defaults to Podman on every platform.

The job requires no Azure credentials. If you accept the Service Bus emulator and SQL Server container terms for CI, set the GitHub Actions repository variable `MINIBUS_CI_ACCEPT_EULA` to `Y`. The job fails if acceptance is missing, a dependency is unavailable, or a required test fails, skips or goes missing.

The [ruleset for `main`](https://github.com/kipurane/MiniBus/rules/29435615) requires **SQL Server, Azurite and Service Bus emulator** from GitHub Actions. Keep the required check name in sync with the workflow job name. The [live Azure workflow](.github/workflows/live-azure-servicebus-tests.yml) runs on manual dispatch and when a same-repository pull request opens, excluding Dependabot. It uses a protected environment and skips automatic testing if the secret is unavailable.

### SQL Integration Tests

`MiniBus.Persistence.Sql.Tests` includes SQL Server-backed integration tests. They use Testcontainers by default when Podman is available, so developers do not need to provision a database manually.

Prerequisites for the Testcontainers path:

- Podman must be running. On macOS, start the VM with `podman machine start`.
- On Apple Silicon, the engine must be able to run `linux/amd64` containers.
- The tests use the pinned SQL Server image `mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04` and set the container platform to `linux/amd64`.

On macOS, the [local integration runner](#run-local-integration-tests) discovers the Podman socket and configures Testcontainers for the command. Its full solution mode runs one project at a time to limit simultaneous SQL Server containers. If the test process is interrupted, check `podman ps -a` for leftover test containers because the Ryuk cleanup service is disabled.

The Service Bus emulator acceptance tests use the [Billing sample emulator stack](samples/MiniBus.Samples.Billing.FunctionApp/README.md). Ordinary test runs [skip the emulator workflows](tests/MiniBus.AcceptanceTests/README.md#running-without-the-emulator) when the default broker is offline. The [local integration command](#run-local-integration-tests) requires them to pass. Live Azure Service Bus tests require their own [explicit opt-in](tests/MiniBus.AzureServiceBus.IntegrationTests/README.md).

## Azure Storage payload persistence and audit blobs

Azure Storage persistence is opt-in through [`MiniBus.Persistence.AzureStorage`](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Persistence.AzureStorage). It provides Blob-backed payload storage for opaque payload bytes, claim-check/DataBus storage for large messages, and optional Blob-backed audit writing for processed inbound messages.

```csharp
services.AddMiniBusAzureStoragePersistence(
    connectionString,
    containerName: "minibus-payloads",
    options =>
    {
        options.BlobNamePrefix = "payloads";
        options.PayloadRetention = TimeSpan.FromDays(7);
    })
    .AddMiniBusAzureBlobClaimCheck(payloadThresholdBytes: 128 * 1024);
```

The final call enables outgoing claim-check. Keep blobs available through the longest scheduling, retry and replay window. Retention metadata alone does not delete blobs. Each new message uses its own body or Blob reference, even when the incoming message was a claim-checked retry.

Applications can also register a caller-provided `BlobContainerClient` factory when they need custom Azure SDK client ownership. With the default MiniBus registrations, that delegate is evaluated when the singleton payload store or audit writer is constructed, so the resulting `BlobContainerClient` is normally reused for the lifetime of the service provider rather than recreated on every payload or audit operation. Callers can return a new client if they need custom ownership semantics, but reusing a cached `BlobContainerClient` is usually the better choice when sharing Azure SDK configuration and connection pools across components. The payload store returns MiniBus-owned payload references containing container name, blob name, payload id, length, content type, creation timestamp, and optional expiry timestamp; handlers and message contracts do not need to reference Azure SDK types.

Blob-backed audit writing is registered separately so applications can opt in without changing handler code:

```csharp
services.AddMiniBusAzureBlobAudit(
    connectionString,
    auditContainerName: "minibus-audits",
    options =>
    {
        options.AuditBlobNamePrefix = "audits";
        options.AuditRetention = TimeSpan.FromDays(30);
    });
```

Audit records are written before final completion or dead-letter settlement and include message identity, correlation metadata, headers, outcome, retry/dead-letter metadata, and inline body or claim-check reference context. Audit write failures are treated as processing failures when auditing is enabled, so MiniBus does not silently complete a message that was expected to be audited.

`MiniBus.Persistence.AzureStorage.Tests` runs Blob Storage integration coverage through Testcontainers-backed Azurite when Podman is available. Set `MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING` to run the same integration coverage against an external Azure Storage account instead of starting Azurite. If neither Podman nor a live connection string is available, those integration tests skip with a clear reason.

If Podman is unavailable, the SQL Server-backed tests skip with a clear reason and the normal unit tests still run.

To use an existing SQL Server/Azure SQL database instead of Podman, set `MINIBUS_SQLSERVER_TEST_CONNECTION_STRING` before running the tests:

```bash
export MINIBUS_SQLSERVER_TEST_CONNECTION_STRING='Server=localhost,1433;Database=master;User Id=sa;Password=Your_password123;TrustServerCertificate=True;Encrypt=True'
dotnet test tests/MiniBus.Persistence.Sql.Tests/MiniBus.Persistence.Sql.Tests.csproj --filter FullyQualifiedName~SqlServerIntegrationTests
```

When the environment variable is set, the integration tests use that database and create isolated `MiniBusTest_<guid>` schemas inside it. When it is not set, they try the Testcontainers with Podman path.

### Live Azure Service Bus Integration Tests

[`MiniBus.AzureServiceBus.IntegrationTests`](https://github.com/kipurane/MiniBus/tree/main/tests/MiniBus.AzureServiceBus.IntegrationTests) verifies routed command sends, event publishing, scheduled delivery, metadata round-tripping, completion, abandon/redelivery, immediate retry, delayed retry deduplication and subscriber isolation, dead-letter diagnostics, and deterministic outbox replay identity against the production Azure Service Bus service.

The suite requires a dedicated caller-managed namespace and a connection string with send, listen, and entity-management rights. It creates isolated entities prefixed with `minibus-live`, uses bounded waits, and performs best-effort cleanup. Azure namespace and messaging charges still apply.

Enable the suite explicitly:

```bash
export MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS=true
export MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING='<dedicated test namespace connection string>'

dotnet test tests/MiniBus.AzureServiceBus.IntegrationTests/MiniBus.AzureServiceBus.IntegrationTests.csproj \
  --filter Category=LiveAzureServiceBus
```

Without both variables, live tests skip and the normal solution build does not contact Azure. Once enabled, authentication, authorization, network, setup, and broker timeout failures fail rather than skip. Connection strings and shared access keys are not written to test diagnostics. If a run is interrupted, use Azure Portal or Service Bus Explorer to remove stale `minibus-live` subscriptions, topics, and queues after confirming that no active run owns them. See the test project's README for the detailed cleanup and troubleshooting path.

### Reference Solution Acceptance Tests

[`MiniBus.AcceptanceTests`](https://github.com/kipurane/MiniBus/tree/main/tests/MiniBus.AcceptanceTests) provides a small high-level canary layer above the unit, adapter, transport, SQL, and Azure Storage suites.

Tier 1 acceptance tests are always-on and infrastructure-free. They build a real service provider from sample-style MiniBus registration, use recording transport and settlement doubles, and process a realistic billing workflow without Podman, live Azure Service Bus, or a real Azure Functions host.

Tier 2 acceptance tests verify one SQL-backed reference workflow. They use the same SQL Server Testcontainers path as the SQL persistence integration tests, or `MINIBUS_SQLSERVER_TEST_CONNECTION_STRING` when an external SQL Server/Azure SQL database should be used. If neither Podman nor the external connection string is available, SQL-backed acceptance tests skip with a clear reason.

Run the acceptance tests:

```bash
dotnet test tests/MiniBus.AcceptanceTests/MiniBus.AcceptanceTests.csproj
```

## Operational Tooling

MiniBus tooling is local and SQL-first. `MiniBus.Tooling.Core` defines provider-neutral records and query/action contracts so CLI, API, and UI surfaces describe the same state. `MiniBus.Tooling.Sql` reads the existing SQL inbox, outbox, and saga tables without changing runtime behavior. `MiniBus.Tooling.Cli` is the command-line front door for troubleshooting, and `MiniBus.Tooling.Web` packages a read-only ASP.NET Core Minimal API plus React/TypeScript UI for browser-based inspection.

Provide a read-only SQL connection through the process environment variable `MINIBUS_TOOLING_SQL_CONNECTION_STRING`. The CLI rejects connection strings in arguments. List and timeline queries default to 100 records and accept limits from 1 to 500. Use endpoint, time and identity filters to narrow larger selections.


```bash
minibus inbox list --endpoint Billing
minibus outbox list --status Pending --limit 20
minibus sagas list --correlation-id correlation-1
minibus show message --message-id message-1
minibus show correlation --correlation-id correlation-1 --format json
```

The CLI defaults to compact table output and supports `--format json` for scripts and CI diagnostics. Common filters include `--endpoint`, `--message-id`, `--correlation-id`, `--status`, `--from`, `--to`, and `--limit`.

Run [`minibus doctor`](src/MiniBus.Tooling.Cli/README.md#deployment-doctor) to check a deployment against SQL metadata, Service Bus routes and filters, claim-check access, exported host settings and recent processing telemetry.

The CLI also inspects Azure Service Bus independently of SQL. Use `minibus broker queues`, `minibus broker topics`, or `minibus broker subscriptions --topic domain-events` to list entities and available counts. Use `minibus broker dlq peek --queue billing-queue --limit 10` to peek at dead-letter message metadata or `minibus broker dlq group --queue billing-queue` to investigate repeated failures. See the [CLI README](src/MiniBus.Tooling.Cli/README.md#azure-service-bus-inspection) for connection settings, permissions, and subscription peek.

The first explicit action is bounded SQL outbox draining. The action model and SQL implementation reuse `SqlMiniBusOutboxDispatcher`; dispatch still requires an application-configured transport dispatcher, routes, serializer, and message assemblies. The standalone CLI exposes the command shape but reports that drain is unsupported unless a host supplies those dispatch dependencies:

```bash
minibus outbox drain --max-batches 5
```

`MiniBus.Tooling.Web` exposes read-only API endpoints under `/api/tooling` for inbox, outbox, saga, and message/correlation timeline inspection. See [web access controls](src/MiniBus.Tooling.Web/README.md#configuration) before use. Configure SQL access through `MiniBus:Tooling:Sql:ConnectionString` and optionally `MiniBus:Tooling:Sql:SchemaName`.

For an authorized host action outside the inspection tools, see [single-message dead-letter recovery](src/MiniBus.Tooling.AzureServiceBus/README.md#recover-one-dead-lettered-message).

The web UI lists operational records, shows selected record details, and displays best-effort timelines with unavailable sources called out explicitly. Tooling omits full message bodies, full saga data, and credentials by default. The local reference stack runs under `samples/MiniBus.Samples.AppHost`. [Peek at a dead-letter sample](src/MiniBus.Tooling.Web/README.md#dead-letter-samples) alongside a timeline with an optional server-side Service Bus setting. Tooling Web remains read-only. The [local showcase](samples/MiniBus.Samples.Showcase/README.md) hosts its own recovery action for the session’s Inventory queue.

## Development Workflow

MiniBus tracks [development and feature TODOs](openspec/backlog.md#remaining-feature-backlog), [performance work](openspec/backlog.md#throughput-and-operations) and [deferred ideas](openspec/backlog.md#deferred-feature-backlog) in OpenSpec.

Use the [OpenSpec review checklist](openspec/review-checklist.md) to record evidence for each task and review coverage before archiving.

Useful commands:

```bash
dotnet test --no-restore
dotnet pack MiniBus.sln -c Release
./eng/verify-templates.sh
openspec status
openspec list
```

The [SQL package check](eng/verify-sql-package.py) requires Python 3 and .NET SDKs 10 and 11. Run `python3 eng/verify-sql-package.py` to compare the packaged scripts with source and build a clean consumer under each SDK.

## Status

MiniBus is a preview framework. The next priority is to [validate deployment, delivery and scaling on Azure](openspec/backlog.md#production-deployment-priorities). The [sample and tooling backlog](openspec/backlog.md#local-deployment-work) lists work that can proceed without an Azure subscription.
