# MiniBus Acceptance Tests

This project contains high-level reference solution tests. These tests are a small canary layer above the unit, adapter, transport, SQL, and Azure Storage suites.

Tier 1 tests are always-on and infrastructure-free. They build real service providers from sample-style MiniBus registration, use recording transport and settlement doubles, and process a realistic billing workflow that dispatches to Inventory without Podman, live Azure Service Bus, or a real Azure Functions host.

Tier 2 tests verify the SQL-backed Billing reference workflow, including durable inbox/outbox/saga effects, duplicate inbox delivery handling, and outbox draining through the configured transport abstraction. They use the same SQL Server Testcontainers path as the SQL persistence integration tests, or `MINIBUS_SQLSERVER_TEST_CONNECTION_STRING` when an external SQL Server/Azure SQL database should be used. If neither Podman nor the external connection string is available, SQL-backed acceptance tests skip with a clear reason.

The [outgoing message tests](OutgoingMessageMetadataTests.cs) exercise a claim-checked retry with inline and offloaded children. Tier 1 checks direct delivery and retry copies. Tier 2 dispatches each stored operation twice and checks the SQL inbox and received bodies. Run both with `dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~OutgoingMessageMetadata`.

See the [local integration setup](../../README.md#run-local-integration-tests) for the full suite with automatic Podman discovery, or the [pull request checks](../../README.md#pull-request-checks) to run Tier 1 without local services.

To keep sample Functions running, use [isolated verification](../../README.md#isolated-runs). It routes the broker, schema applier, Billing processor and outbox queries to disposable services.

For shared runs, the Service Bus emulator tests require the [Billing sample stack](../../samples/MiniBus.Samples.Billing.FunctionApp/README.md). Stop the sample Function hosts before running the tests so they do not consume the same messages. The SQL-backed emulator scenario also uses the compose SQL endpoint on `localhost:14333`, applies the packaged schema scripts and drains Billing outbox work. The default emulator endpoint is `localhost:5672`. Set `MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING` for another endpoint or `MINIBUS_SERVICEBUS_EMULATOR_RECEIVE_TIMEOUT_SECONDS` to increase the default 10-second receive wait. The [integration job](../../.github/workflows/integration.yml) sets this to 90 seconds to allow for a one-minute Billing queue lock and redelivery. Missing correlated messages still fail the test.

## Rolling upgrades

Run `ACCEPT_EULA=Y python3 eng/verify.py integration --isolated` with the [local prerequisites](../../README.md#run-local-integration-tests). The runner owns the disposable stack. The [scenario](RollingUpgradeScenario.cs) needs exclusive access to an empty `batch-test-queue` and creates a temporary SQL schema.

Run the offline check before deployment.

```sh
dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~RollingUpgradeCompatibilityTests
```

[Worker V1](../RollingUpgrade/V1/Worker.cs) and [worker V2](../RollingUpgrade/V2/Worker.cs) compile separately with assembly versions 1.0.0.0 and 2.0.0.0. Each owns its command, handler and saga. Both use [Balance](../RollingUpgrade/State/Balance.cs) from Upgrade.State pinned at 1.0.0.0. The [compatibility tests](RollingUpgradeCompatibilityTests.cs) compare both registrations with a fixed release key and exercise a mismatch that changes only the assembly version.

For your own release, capture each deployed saga's exact `DataType` from the SQL Sagas table or the previous build. Compare it ordinally with `SqlSagaDataSerializer.GetDataTypeName(definition.DataType)` for the corresponding candidate registration. Keep the baseline independent of the candidate. A mismatch can start a second saga for an existing correlation. Block rollout until you restore the original identity or [migrate the rows and rehearse rollback](../../README.md#upgrading-a-contract). Check JSON compatibility separately.

The rehearsal loads both assemblies in one process on the current MiniBus runtime with a shared endpoint and wire name. V1 records one unit per invoice. After adding a nullable source column, V2 dispatches both pending commands. V1 and V2 each apply two more units. Swapping the deliveries between processors must leave both balances at three. After V2 shuts down, V1 completes another replay of V2’s input without changing either balance. V1 then dispatches and applies the final four units even with V2's extra JSON field. Both original balances must reach seven with no work pending. See the [rollback guide](../../README.md#rolling-upgrades-and-rollback).

## Generated Billing pipeline

For `BillingTimeouts_CompletesOnlyMatchingInvoiceOnce`, use a fresh, exclusive loopback emulator with an empty `billing-timeouts` queue. The test shortens one deadline and leaves the control invoice scheduled for seven days. Use isolated verification for cleanup or recreate the disposable broker after direct execution.

Use a fresh, exclusive loopback Billing emulator and SQL Server for the [steady, burst and recovery cases](../../docs/hosted-delivery.md#verify-the-billing-pipeline-locally). Run `dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~GeneratedPipeline` against that stack or use isolated integration for automatic teardown. Each case drops its own SQL schema. Recreate a manually managed disposable stack after testing to remove scheduled seven-day timeouts or interrupted work.

## Compare single and grouped receives

Use a fresh Billing emulator with the current topology and exclusive access to `batch-test-queue` and its dead-letter queue. Recreate the disposable emulator after an interrupted run. From the repository root with the emulator running, use

```sh
dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~BatchReceiving --logger "console;verbosity=detailed"
```

Discard the first warm-up row. If partial receives split the three outcomes across groups, the test drains and verifies the dead letters before trying a fresh workload. It allows up to three grouped passes and reports each separately. Processing or settlement failures stop the test immediately. Compare actual group sizes, elapsed time and minimum remaining lock using the [scaling guide](../../docs/scaling-on-azure.md#batch-receiving). The isolated integration runner also requires this case and removes its stack afterward.

## Sessions and delayed retries

Session recovery needs a loopback management port and exclusive access to `session-test-queue`, the `orders` subscription on `session-test-events`, `session-retry-queue` and their dead-letter queues. The subscription test holds the source session while receiving the replay on the dedicated queue with the same key. It refuses to replay an existing dead letter. Use a fresh disposable emulator after an interrupted run. The shared stack uses AMQP 5672 and management 5300. The isolated runner supplies both ports. For direct tests with a custom localhost AMQP port, set `MINIBUS_PORT_5300` to the same emulator’s published management port. Non-loopback endpoints skip this local-only case.

Restart the emulator after updating the Billing topology. The session test uses two independent clients on `session-test-queue` to check exclusive ownership and progress on a second key. Run `dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~DelayedRetry` to check repeated scheduling on a duplicate-detecting queue, isolation between two subscriptions and the SQL inbox after two failures. The broker tests use the dedicated `retry-test-queue` and `retry-test-events` entities.

## Required local integration run

Use the [local integration command](../../README.md#run-local-integration-tests) to start or reuse the Billing stack, wait for the broker topology and verify every emulator and SQL-backed acceptance case ran. Run shared verification separately from other broker tests to avoid competing consumers.

## Running without the emulator

Run `dotnet test MiniBus.sln` without excluding the emulator fixture. When `localhost:5672` is unreachable and no connection override is set, xUnit skips all emulator workflows. An explicit connection string bypasses the local broker probe. Connection errors on that path fail the test.

To see individual skip reasons, run the fixture with normal console verbosity from the repository root after building the solution.

```bash
dotnet test tests/MiniBus.AcceptanceTests --no-build --filter FullyQualifiedName~ServiceBusEmulatorBillingWorkflowTests --logger 'console;verbosity=normal'
```

With the broker running, an unavailable compose SQL port skips only the SQL outbox workflow. A missing Inventory queue skips the two Billing workflows. Running sample Function hosts skip the workflows that check for competing consumers. SQL Server and Azurite fixtures outside this class have their own prerequisites.

With the default broker offline, `python3 eng/test_emulator_skips.py` checks that the installed adapter records all emulator skips and the required integration verifier rejects the report. Use the [required local run](#required-local-integration-run) for broker coverage.
