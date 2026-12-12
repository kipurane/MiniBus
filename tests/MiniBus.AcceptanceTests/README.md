# MiniBus Acceptance Tests

This project contains high-level reference solution tests. These tests are a small canary layer above the unit, adapter, transport, SQL, and Azure Storage suites.

Tier 1 tests are always-on and infrastructure-free. They build real service providers from sample-style MiniBus registration, use recording transport and settlement doubles, and process a realistic billing workflow that dispatches to Inventory without Podman, live Azure Service Bus, or a real Azure Functions host.

Tier 2 tests verify the SQL-backed Billing reference workflow, including durable inbox/outbox/saga effects, duplicate inbox delivery handling, and outbox draining through the configured transport abstraction. They use the same SQL Server Testcontainers path as the SQL persistence integration tests, or `MINIBUS_SQLSERVER_TEST_CONNECTION_STRING` when an external SQL Server/Azure SQL database should be used. If neither Podman nor the external connection string is available, SQL-backed acceptance tests skip with a clear reason.

The [outgoing message tests](OutgoingMessageMetadataTests.cs) exercise a claim-checked retry with inline and offloaded children. Tier 1 checks direct delivery and retry copies. Tier 2 dispatches each stored operation twice and checks the SQL inbox and received bodies. Run both with `dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~OutgoingMessageMetadata`.

See the [local integration setup](../../README.md#run-local-integration-tests) for the full suite with automatic Podman discovery, or the [pull request checks](../../README.md#pull-request-checks) to run Tier 1 without local services.

The Service Bus emulator tests require the [Billing sample stack](../../samples/MiniBus.Samples.Billing.FunctionApp/README.md). Stop the sample Function hosts before running the tests so they do not consume the same messages. The SQL-backed emulator scenario also uses the compose SQL endpoint on `localhost:14333`, applies the packaged schema scripts and drains Billing outbox work. The default emulator endpoint is `localhost:5672`. Set `MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING` for another endpoint or `MINIBUS_SERVICEBUS_EMULATOR_RECEIVE_TIMEOUT_SECONDS` to increase the default 10-second receive wait.

Restart the emulator after updating the Billing topology. Run `dotnet test tests/MiniBus.AcceptanceTests --filter FullyQualifiedName~DelayedRetry` to check repeated scheduling on a duplicate-detecting queue, isolation between two subscriptions and the SQL inbox after two failures. The broker tests use the dedicated `retry-test-queue` and `retry-test-events` entities.

## Required local integration run

Use the [local integration command](../../README.md#run-local-integration-tests) to start or reuse the Billing stack, wait for the broker topology and verify every emulator and SQL-backed acceptance case ran. Run it separately from other broker tests to avoid competing consumers.

## Running without the emulator

The current xUnit setup can report `$XunitDynamicSkip$` as a failure when the emulator is unavailable. For a local run without that stack, use this filter from the repository root.

```bash
dotnet test MiniBus.sln --filter 'FullyQualifiedName!~ServiceBusEmulatorBillingWorkflowTests'
```

This excludes all emulator scenarios. SQL Server and Azurite still use their own prerequisites. Report the exclusion separately from skips and run the unfiltered suite with the emulator for transport coverage.
