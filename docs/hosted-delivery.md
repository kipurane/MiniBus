# Measure delivery through Azure Functions

Run one case at a time on disposable resources. The .NET driver uses MiniBus transport and SQL persistence directly, like the [local benchmark](delivery-benchmark.md). A separate Functions app consumes messages, commits SQL saga effects and explicitly completes each delivery. This measures a hosted receiver. The producer and single polling dispatcher run on the driver machine. The experiment bypasses MiniBusProcessor, generated wrappers and the production dispatcher timer.

## Prepare a deployment

Use the [Bicep benchmark profile](../infra/README.md) for a disposable Flex deployment. It configures the receiver settings and separate broker policies. For manual setup follow these steps.

1. Set a budget, a time limit and a maximum instance count. Use a fresh resource group with a dedicated Service Bus namespace, SQL server and database named `MiniBusBenchmark`, Storage account and .NET 10 isolated Functions app. Use a non-session queue named `minibus-benchmark` with duplicate detection disabled. Exclude all other senders, consumers and dispatchers. A name check cannot establish resource ownership.
2. Apply [SQL scripts](../src/MiniBus.Persistence.Sql/Schema) in filename order, then [receipts.sql](../eng/HostedDelivery/receipts.sql) once. Allow both clients to access this database. Give the driver a queue Send policy. For [trigger scaling](https://learn.microsoft.com/azure/azure-functions/functions-bindings-service-bus-trigger), use a separate namespace policy with Manage, Listen and Send for the Functions app only. Keep secrets in protected settings.
3. Set `BenchmarkConsent=isolated`, `BenchmarkQueue=minibus-benchmark`, `BenchmarkSql` (SQL connection string) and `BenchmarkBus` (the corresponding Service Bus connection string) on **both** the driver and Functions app. Set `AzureWebJobsStorage` to the isolated storage connection string on the app. Blob cases need container creation, read and write access. Keep the driver's environment out of build artifacts.
4. From the repository root publish the worker and deploy the contents of the output directory using the app's normal deployment method. Verify that only `MeasureDelivery` is listening. Place the driver in the same region and record its size.

```sh
dotnet publish eng/HostedDelivery -c Release -o artifacts/hosted
dotnet artifacts/hosted/HostedDelivery.dll --measure flex direct burst 4 unique 1024 1 0 inline unknown
```

## Run matched pairs

The arguments after `--measure` are positional. Change one dimension at a time.

| Argument | Options |
| --- | --- |
| Plan label | `flex`, `premium`, `consumption` or `local` for a disposable loopback emulator with an exclusive `billing-queue` and no Billing consumers |
| Path | `direct` or `outbox` |
| Load | `cold` offers one command. `steady` offers 100 at 20 ms intervals. `burst` and `fault` offer 100 immediately. |
| Producer workers | 1 or 4 |
| Saga keys | `shared` or `unique` |
| ASCII payload bytes before JSON framing | 1024 or 65536 |
| Commands per producer group | 1 or 20, always 1 for cold. Outbox commits one group per transaction. Direct sends each group sequentially. |
| Delay inside consumer transaction in ms | 0 or 100 |
| Storage | `inline` or `blob` to also create/check the container, upload and read back the payload inside the transaction |
| Case cost in USD | Decimal estimate or `unknown` (JSON null). Reconcile against actual billed usage by time window and run ID. |

For a cold candidate, let the app scale to zero first. Verify startup and instance activity in host traces before labelling a result cold. Repeat separately for each path. Warm up before measuring the other loads. Run steady, burst and fault with both worker counts and both key distributions on each path. Repeat bursts with slow handlers, Blob I/O, larger payloads and groups of 20. Fault injects one pre-send error and one lost acknowledgement. The retry must yield 101 completions and exactly one suppressed duplicate at index 1. This simulates sender failures only.

## Interpret and clean up

- Each JSON row includes a run ID and UTC start. Latency uses nearest ranks from scheduled arrival to the driver's first observation of each post-completion receipt. It includes queueing, the SQL receipt write and polling every 50 ms plus query time. Useful throughput and drain from the last offer include dispatch and the final evidence read. Counter verification runs afterward. Failure, missing evidence or a five-minute driver deadline invalidates the case.
- Instances count distinct receipt writers using WEBSITE_INSTANCE_ID with machine name fallback. Check overlap separately. Record the deployed [host settings](../eng/HostedDelivery/host.json), overrides, plan size, workers per instance and scale limits. Defaults request eight concurrent calls and no prefetch. The consumer and outbox producer each limit concurrent SQL sessions to two per process. Slot wait sums time acquiring these application pool slots. Open time includes SqlClient pool acquisition and login, plus session creation on the producer. Internal SqlClient pool waits cannot be isolated from these totals. Transaction time sums consumer transaction work including saga retries. Producer transaction time covers outbox reservation through commit. All durations use milliseconds.
- Capture CPU and allocation profiles on both processes in separate matched runs. Inspect JSON serialization, header copies, Blob container checks and, on the application endpoint using MiniBusProcessor, handler reflection. Save profiles beside configuration and billing evidence before proposing optimizations. Keep local observations separate.
- On error stop offering traffic. The driver cannot recall accepted sends. Inspect pending rows, active and dead-letter counts and logs, including a possible completion before receipt failure. Discard contaminated runs. Stop the app, export sanitized evidence, then delete only the disposable group including blobs, database, broker and compute. Verify deletion and final charges. The tool never provisions or removes Azure resources.

## Verify the Billing pipeline locally

Run `ACCEPT_EULA=Y ./eng/test-integration.sh --isolated` after accepting the SQL Server and Service Bus emulator terms. The runner requires all three [pipeline tests](../tests/MiniBus.AcceptanceTests/BillingPipelineScenario.cs) and removes the disposable stack. They invoke the [published worker’s generated functions](../samples/MiniBus.Samples.Billing.FunctionApp/BillingTriggers.cs) and dispatcher method in process with real broker settlement, Billing registration and SQL.

Each case matches the direct, one-worker, unique-key, 1024-byte ASCII field, single-command, zero-delay, inline baseline. The steady case targets one offer every 20 ms. Burst and fault offer without pacing. Consumption starts after offering, and the test invokes the timer explicitly. These are correctness checks. The host scheduler, trigger binding, scale and end-to-end latency still need a deployed run.

| Evidence per run | Steady or burst | Fault |
| --- | ---: | ---: |
| Completed commands | 100 | 101 |
| Handler attempts | 100 | 101 |
| Completed events and persisted sagas | 100 each | 100 each |
| Receipt command, reservation command and scheduled timeout | 100 each | 100 each |
| Pending operations before and after each timer invocation | 300 → 0, 100 → 0 | 300 → 0, 100 → 0 |

Fault reuses the benchmark's pre-send error at index 0 and lost acknowledgement at index 1. Each retries after one second. The first invoice also fails once after the handler stages its work. The processor retries immediately. The duplicate of the second invoice must complete without another handler attempt.

### Check the published Billing hosts

Publish to two empty directories from the repository root.

```bash
dotnet publish samples/MiniBus.Samples.Billing.FunctionApp -c Release -o artifacts/billing-worker
dotnet publish samples/MiniBus.Samples.Billing.OutboxDispatcher.FunctionApp -c Release -o artifacts/billing-timer
```

Check each `functions.metadata`. Expect only generated `BillingInput` on `billing-queue`, `BillingTimeouts` on `billing-timeouts` and `BillingEvents` on `domain-events/billing` with `autoCompleteMessages: false` in the worker. Its `worker.config.json` must disable worker indexing. Expect only `BillingOutboxDispatcher` in the timer. Deploy each directory to its own [Billing app](../infra/README.md#publish-and-check).

For a local check use fresh disposable [Billing services](../samples/MiniBus.Samples.Billing.FunctionApp/README.md) with no competing listeners or drains. In both shells set `FUNCTIONS_WORKER_RUNTIME=dotnet-isolated`, `BillingSqlEnabled=true`, and explicit `BillingSql`, `ServiceBus` and `AzureWebJobsStorage` connections to the isolated SQL database, emulator and Azurite. Keep local settings out of publish directories.

1. From the worker directory run `dotnet MiniBus.Samples.Billing.FunctionApp.dll --apply-sql-schema`. Run `func start --dotnet-isolated --no-build --port 7171` and confirm all three listeners load. Substitute free ports as needed.
2. Send a [CreateInvoice](../samples/MiniBus.Samples.Billing.FunctionApp/BillingSampleSeeder.cs) and wait for successful manual completion. Expect one inbox row and three pending outbox rows. Resend the same envelope with the same broker and MiniBus message IDs. Check for `skipped-duplicate`, another successful completion and unchanged counts. See the [isolated retry experiment](../openspec/changes/publish-generated-billing-worker/tasks.md#verification) for the transient fault.
3. From the timer directory set `BillingOutboxDispatchSchedule` to `*/5 * * * * *` and run `func start --dotnet-isolated --no-build --port 7173`. Watch scheduled invocations drain the three operations and the subsequent timeout. Confirm subscription completion, two inbox rows, one matching saga, four dispatched operations and zero pending.
4. Peek for one matching command each in `billing-receipts` and `inventory-queue`. These prove dispatch only. Receipt delivery, a completed reservation and seven-day timeout consumption require separate evidence. Stop both hosts and remove the disposable services.

### Outstanding Azure comparison

After approval of the [isolated deployment and cost controls](../infra/README.md), collect the direct and durable baseline first. For the pipeline run, deploy the published Billing worker and enable one timer owner. Keep the same region, plan, limits, warm-up, offered load and SQL tier. Match producer paths separately. Record the revision, effective settings, timestamps, retry attempts, completed IDs, effects by invoice, pending rows, time from last offer to drain, costs and cleanup for each pair. Match sender faults first and label the extra handler failure and timer interruption separately. Report command settlement latency separately from downstream completion because Billing fans out and schedules future work. Discard runs with missing evidence or competing consumers. Follow the cleanup steps above.
