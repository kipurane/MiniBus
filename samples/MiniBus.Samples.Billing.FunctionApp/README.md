# MiniBus.Samples.Billing.FunctionApp

For optional local failure and retry counts, [enable processing health export](../../src/MiniBus.Tooling.Cli/README.md#export-from-the-local-sample-workers) before starting both workers.

Set `BillingRequireSharedState=true` before scaling. This flag or a nonblank `WEBSITE_SITE_NAME` requires `BillingSqlEnabled=true` and an explicit `BillingSql` connection at startup. [Check shared state and dispatcher capacity](../../docs/scaling-on-azure.md#check-the-reference-apps-before-scaling).

This sample is the runnable Billing reference workflow for MiniBus. Together with the sibling Inventory Function App under `samples/MiniBus.Samples.Inventory.FunctionApp`, it shows a focused two-endpoint local path through Azure Service Bus transport:

- [generated queue and subscription triggers](BillingTriggers.cs) with manual settlement
- `AddMiniBusAzureFunctions` registration
- `SystemTextJsonMessageSerializer` registration
- a command handler that publishes `InvoiceCreated`, sends `ReserveInventory` to Inventory, and sends `SendInvoiceReceipt`
- a separate Inventory endpoint that owns `inventory-queue` and handles `ReserveInventory`
- a Billing saga that reacts to `InvoiceCreated` and requests a timeout
- real `ServiceBusClient` and `AzureServiceBusSender` registration
- explicit Service Bus routes and recoverability settings
- an opt-in SQL-backed reliability path for inbox, outbox, and saga state
- a separate timer-triggered Billing SQL outbox dispatcher Function App

## Build

The samples still build without running local infrastructure:

```bash
dotnet build samples/MiniBus.Samples.Billing.FunctionApp/MiniBus.Samples.Billing.FunctionApp.csproj
dotnet build samples/MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp/MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp.csproj
dotnet build samples/MiniBus.Samples.Inventory.FunctionApp/MiniBus.Samples.Inventory.FunctionApp.csproj
```

## Local Billing And Inventory Workflow

The sample binds all Compose ports to IPv4 loopback. The startup script and shared integration runner reuse a random password stored in the ignored, mode-600 file `artifacts/.billing-password` unless you supply `MSSQL_SA_PASSWORD`. For manual Compose commands and SQL-enabled Functions, run these commands from the repository root in each terminal before starting services.

```bash
python3 eng/billing_credentials.py
export MSSQL_SA_PASSWORD="$(cat artifacts/.billing-password)"
```

If you already supply your own password, keep that environment setting instead. Recreate any stack started with the old defaults after stopping its consumers. Never reuse sample credentials outside this stack.

The default workflow uses the Azure Service Bus emulator configuration under `servicebus-emulator/`. Its compose file starts the emulator, its SQL Server dependency, and Azurite for the `AzureWebJobsStorage` value used by the local Functions hosts.

Prerequisites:

- Podman with Linux containers and a Compose provider such as `podman-compose`
- Azure Functions Core Tools for `func start`

For the full local reference stack, `samples/MiniBus.Samples.AppHost` composes the Billing Function App, Inventory Function App, Billing SQL outbox dispatcher Function App, `MiniBus.Tooling.Web`, SQL Server, Azurite, and the Azure Service Bus emulator with one shared set of local settings. Stop any manually started compose stack first so the AppHost can own the local emulator and SQL ports:

```bash
cd samples/MiniBus.Samples.Billing.FunctionApp/servicebus-emulator
podman compose down
cd ../../..
ACCEPT_EULA=Y dotnet run --project samples/MiniBus.Samples.AppHost/MiniBus.Samples.AppHost.csproj
```

The AppHost runs the idempotent MiniBus SQL schema applier before the Billing Function App, Billing outbox dispatcher, and `MiniBus.Tooling.Web` start.

After the AppHost is running, seed the workflow from another terminal:

```bash
./samples/MiniBus.Samples.Billing.FunctionApp/seed-local.sh
```

Use the Aspire dashboard to open `MiniBus.Tooling.Web` and inspect the same Billing SQL inbox, outbox, saga, and timeline state. The manual script path below remains supported when you want to run or debug each piece separately.

The Billing sample runner starts the local infrastructure, waits for the Service Bus emulator to load the reference topology, checks the emulator and Azurite ports, then starts the Billing Function App in the foreground:

```bash
ACCEPT_EULA=Y ./samples/MiniBus.Samples.Billing.FunctionApp/run-local.sh
```

The script requires `ACCEPT_EULA=Y` so the Azure Service Bus emulator and SQL Server license acceptance is explicit. To start the pieces manually instead, start the compose stack first:

```bash
cd samples/MiniBus.Samples.Billing.FunctionApp/servicebus-emulator
ACCEPT_EULA=Y podman compose up -d
```

Wait until the emulator has loaded `Config.json` and created the reference entities:

```bash
podman compose logs -f emulator
```

Continue after the emulator logs `User defined entities created for SB Emulator` and `Emulator Service is Successfully Up!`. If the Functions host was already polling `billing-queue` before those messages appeared, stop it and run `func start` again after the emulator is ready.

Run the Billing Function App from the sample directory:

```bash
cd samples/MiniBus.Samples.Billing.FunctionApp
func start
```

In a second terminal, start the Inventory Function App on a different local Functions host port:

```bash
./samples/MiniBus.Samples.Inventory.FunctionApp/run-local.sh
```

Set `MINIBUS_INVENTORY_FUNCTIONS_PORT` before that command when port `7072` is already in use. To start Inventory manually:

```bash
cd samples/MiniBus.Samples.Inventory.FunctionApp
func start --port 7072
```

In a third terminal, seed the first Billing command through the repo-owned sender path:

```bash
./samples/MiniBus.Samples.Billing.FunctionApp/seed-local.sh
```

If that terminal is already in `samples/MiniBus.Samples.Billing.FunctionApp`, use `./seed-local.sh`. The seed script builds the sample and invokes its compiled DLL directly because Azure Functions build targets redirect `dotnet run` for this project into `func host start`.

The seed command sends `CreateInvoice` to the emulator-backed `billing-queue` with MiniBus message-type, message-id, content-type, and correlation metadata. The running Functions hosts should then show:

1. `BillingInput` processing the command.
2. `CreateInvoiceHandler` logging invoice creation.
3. `Billing sample sent Service Bus message ... to inventory-queue.` for the Inventory command.
4. `InventoryInputFunction` processing the `ReserveInventory` command.
5. `ReserveInventoryHandler` logging the reservation.
6. `Billing sample sent Service Bus message ... to billing-receipts.` for the receipt command.
7. `Billing sample sent Service Bus message ... to domain-events.` for the `InvoiceCreated` publication.
8. `BillingEvents` processing the `billing` subscription copy.
9. `Billing sample scheduled Service Bus message ... to billing-timeouts ...` after the Billing saga requests its timeout.

The default local connection string lives in `local.settings.json`:

```json
"ServiceBus": "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
```

Set the `ServiceBus` environment variable before the seed command when it should send to another Service Bus connection string.

### Verify manual settlement

With the local emulator ready, start Billing with `AzureFunctionsJobHost__logging__logLevel__default=Debug func start` in the sample directory. Check the per-function overrides for `BillingInput`, `BillingEvents` and `BillingTimeouts`. All three should set `AutoCompleteMessages` to false even when the host default is true.

Seed one invoice with SQL disabled. For the command and event triggers, check for one `CompleteAsync start` and matching `CompleteAsync done` followed by a successful function result. Use debug logging only for the local check because the output can include message and lock identifiers.

## Emulator Topology

The emulator config and `BillingTopology` agree on these entities:

- input queue: `billing-queue`
- outgoing receipt queue: `billing-receipts`
- Inventory command queue: `inventory-queue`
- published event topic: `domain-events`
- Billing event subscription: `billing`
- scheduled timeout queue: `billing-timeouts`
- Functions connection setting: `ServiceBus`

Billing routes delayed retries of `InvoiceCreated` to `billing-queue`. The existing `BillingInput` trigger passes them to the same processor as the `billing` subscription. Other subscribers only receive the initial publication.

The acceptance suite also uses `retry-test-queue` with duplicate detection and `retry-test-events` with `healthy` and `failing` subscriptions.

Restart the emulator containers after changing `servicebus-emulator/Config.json`; emulator entity configuration is read when the emulator starts.

### Service Bus deployment review

Compare [Billing routes](MiniBusFunctionAppConfiguration.cs), [Inventory input](../MiniBus.Samples.Inventory.FunctionApp/InventoryInputFunction.cs) and the [emulator configuration](servicebus-emulator/Config.json) with the target namespace. Check the `ServiceBus` setting in each host, including the separate SQL outbox dispatcher when enabled. Use a deployment identity to inspect entities and rules. Give Send access to the process that dispatches each operation and Listen to its consumer.

| Operation | Destination | What to verify |
| --- | --- | --- |
| Seed `CreateInvoice` | `billing-queue` | The seed client can send and [BillingInput](BillingTriggers.cs) listens. Billing can also schedule retries here. |
| Send `ReserveInventory` | `inventory-queue` | Inventory listens. It uses immediate retries only. |
| Send `SendInvoiceReceipt` | `billing-receipts` | Verify receipt arrival. The sample has no receipt consumer. |
| Publish `InvoiceCreated` | `domain-events` | [BillingEvents](BillingTriggers.cs) listens on subscription `billing`. |
| Schedule `InvoicePaymentTimeout` | `billing-timeouts` | Verify the [saga](Sagas/BillingSaga.cs) schedule is accepted for seven days later. [BillingTimeouts](BillingTriggers.cs) needs Listen for delivery and Send for delayed retries on this same queue. |

Before deploying the listener, inspect pending timeouts and confirm the worker uses the same SQL state as the invoice handlers. The worker completes only the active saga with the matching invoice ID and sets `PaymentTimedOut`. Completed and unknown invoices are acknowledged without creating state. In-memory state disappears on restart. The dispatcher needs Send for the original schedule. Billing schedules delayed retries directly using the scheduled destination.

Run `ACCEPT_EULA=Y python3 eng/verify.py integration --isolated` from the repository root after accepting the emulator and SQL Server terms. `BillingTimeouts_CompletesOnlyMatchingInvoiceOnce` shortens one pending deadline in a disposable SQL schema and exercises the generated trigger, duplicate delivery and unmatched invoices.

The emulator declares no custom rule for `billing`. Inspect all deployed rules. On a shared topic, match the message subject `billing.invoice-created` from the [contract mapping](../MiniBus.Samples.Contracts/SampleMessageIdentities.cs) and remove any catch-all rule if only invoices should arrive. In a test namespace, publish a matching event and an unrelated event and check which reach the subscription.

Before enabling delayed retries, follow `MapDelayedRetry<InvoiceCreated>` to `billing-queue`. Check the live queue inventory and deployed trigger bindings. Stop deployment if the queue is missing, if only Inventory listens, or if another endpoint competes with Billing. Local validation cannot detect these conditions. Billing schedules retries directly even with the SQL dispatcher enabled. Force a transient failure past immediate retries in a test namespace and verify the retry reaches BillingInput with the same processor as BillingEvents. A second subscription should see only the original publication.

## SQL-Backed Billing Workflow

The default emulator workflow stays small and dispatches outgoing work directly. The SQL-backed workflow opts into the production reliability shape already provided by `MiniBus.Persistence.Sql`:

- incoming Billing messages are recorded through the SQL inbox
- outgoing receipt commands, Inventory commands, `InvoiceCreated` publications, and timeout schedules are captured in the SQL outbox
- `BillingSaga` state uses SQL saga persistence instead of the sample in-memory saga store
- outbox draining remains an application-owned step
- automatic Functions-native outbox draining can run in the sibling `MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp`

The sample compose file exposes its SQL Server dependency on `localhost:14333` for this reference path. The sample builds its local connection to master from MSSQL_SA_PASSWORD. Set BillingSql explicitly to override it.

1. Start the local infrastructure without starting the Function App yet:

   ```bash
   cd samples/MiniBus.Samples.Billing.FunctionApp/servicebus-emulator
   ACCEPT_EULA=Y podman compose up -d --force-recreate
   ```

   The SQL-backed workflow exposes the emulator SQL dependency on `localhost:14333`. Recreate the sample stack when this compose shape is first applied or after its `mssql` container is recreated; the Service Bus emulator initializes its own gateway and message-container databases in that SQL service during startup, and Azurite is needed by the local Functions host.

2. From the repository root, apply the packaged MiniBus SQL scripts to the configured Billing SQL database:

   ```bash
   ./samples/MiniBus.Samples.Billing.FunctionApp/apply-sql-schema-local.sh
   ```

   The command applies every MiniBus SQL schema script copied into the sample output under `Schema/` in filename order. MiniBus does not apply those scripts automatically when SQL persistence is enabled.

3. Start the Billing Function App with SQL persistence enabled:

   ```bash
   cd samples/MiniBus.Samples.Billing.FunctionApp
   BillingSqlEnabled=true func start
   ```

4. Start the Inventory Function App from another terminal:

   ```bash
   ./samples/MiniBus.Samples.Inventory.FunctionApp/run-local.sh
   ```

5. From the repository root, seed the same Billing command from another terminal:

   ```bash
   ./samples/MiniBus.Samples.Billing.FunctionApp/seed-local.sh
   ```

6. Drain the outbox after `BillingInput` has processed the command.

   For local troubleshooting or scripted acceptance paths, run the manual drain command from the repository root:

   ```bash
   ./samples/MiniBus.Samples.Billing.FunctionApp/drain-outbox-local.sh
   ```

   The first drain sends the captured receipt command, `ReserveInventory` command, and `InvoiceCreated` event through the configured Service Bus routes. After `BillingEvents` processes the event, run the drain command again to dispatch the captured `InvoicePaymentTimeout` schedule. The command reports how many pending Billing outbox operations were dispatched each time.

   For the preferred Azure Functions reference shape, run the separate timer-triggered dispatcher Function App instead:

   ```bash
   ./samples/MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp/run-local.sh
   ```

   The dispatcher app uses the same Billing SQL and Service Bus settings as the processing app, resolves `SqlMiniBusOutboxDispatcher`, and runs a bounded drain on the `BillingOutboxDispatchSchedule` timer. Its default local schedule runs every 15 seconds with `BillingOutboxDispatchMaxBatches=5`.

Set `BillingSql` before `apply-sql-schema-local.sh`, `func start`, and `drain-outbox-local.sh` when the SQL-backed workflow should use another connection string. Set `BillingSqlSchema` only after adapting the schema scripts for that schema through the application deployment flow; the sample schema command intentionally applies the packaged default `MiniBus` schema scripts unchanged.

Set the same `BillingSql`, `BillingSqlSchema`, `ServiceBus`, `BillingOutboxDispatchSchedule`, and `BillingOutboxDispatchMaxBatches` values for `MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp` when it runs as a separate host. Keeping the dispatcher separate makes the production-style ownership visible: the Billing processing app owns Service Bus triggers and SQL commits, while the dispatcher app owns scheduled outbox draining. Small deployments can colocate an equivalent timer-triggered function in the Billing processing app when one host boundary is an intentional tradeoff.

Timer cadence is an application choice. Shorter intervals reduce time-to-dispatch but increase idle polling. Longer intervals reduce idle work but leave committed outbox rows pending longer. Multiple dispatcher instances are safe because SQL claims coordinate rows and abandoned claims become eligible again after the claim lease expires; outgoing delivery remains at-least-once, so receivers should stay idempotent and broker duplicate detection should be used where available.

## Verification

Build verification remains infrastructure-free. When the compose stack is running, the Service Bus emulator acceptance test drives the sample seed path, processes the received Billing command, Inventory command, and Billing event with the same MiniBus processor wiring, verifies the Inventory queue, receipt queue, and Billing subscription outputs, and exercises timeout scheduling dispatch through the emulator:

```bash
dotnet test tests/MiniBus.AcceptanceTests/MiniBus.AcceptanceTests.csproj --filter FullyQualifiedName~ServiceBusEmulatorBillingWorkflowTests
```

Stop the local Function Apps before that test so the test owns the `billing-queue`, `inventory-queue`, and `billing` subscription consumers. The SQL-backed emulator scenario uses the same local SQL endpoint exposed by the compose stack, applies the packaged schema scripts, captures outgoing work in SQL, and drains it through the configured Service Bus transport. The tests ignore older messages from other seeded Billing workflows by matching the unique correlation id they seed for their own run.

The test skips when the emulator is not reachable on `localhost:5672`. Set `MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING` when the emulator is exposed through another connection string.

## Scope Notes

The emulator is the local reference path, not the cloud parity proof. Data and entities do not persist across emulator container restarts, the emulator omits some Azure Service Bus cloud features, and live Azure Service Bus integration coverage remains follow-up work.

`BillingSaga` uses Azure Service Bus scheduled messages for timeout requests and the emulator acceptance path verifies that scheduling call succeeds, directly or after SQL outbox drain depending on the workflow. The sample timeout is due after seven days, so the quick local workflow does not wait for the timeout message to be delivered back to the Function App.

The [Billing project](MiniBus.Samples.Billing.FunctionApp.csproj) references the source generator as an analyzer and imports its build settings explicitly. The Functions SDK uses compiled metadata and the default executor because its own generators cannot see functions produced by another generator. Keep both settings when using a project reference. The NuGet package imports them automatically. See [published host verification](../../docs/hosted-delivery.md#check-the-published-billing-hosts).

SQL inbox/outbox and saga persistence remain opt-in in the Billing sample. Inventory intentionally stays small in this slice: it demonstrates a second endpoint and command ownership without adding SQL persistence, an `InventoryReserved` event, or a broader order workflow. The SQL-backed workflow above keeps schema application and outbox draining visible because production applications own those deployment and scheduling choices.
