# Tasks

## 1. Shared contracts and Service Bus provider

- [x] 1.1 Add provider-neutral broker entity and DLQ metadata models and a reader contract to `MiniBus.Tooling.Core`. Build the project and verify that its public models have no Azure SDK types.
- [x] 1.2 Add `MiniBus.Tooling.AzureServiceBus` and wire it into the solution and CLI. Build the solution to verify the project references and Azure SDK dependency.
- [x] 1.3 Implement queue, topic, and subscription listing. Add provider tests for count mapping, zero versus unavailable counts, fallback on unsupported runtime properties, and passing the requested topic and cancellation through.
- [x] 1.4 Implement bounded peek for queue and subscription DLQs. Add provider tests for destination selection, the requested bound, cancellation, and metadata projection using payload and diagnostic values that must be omitted.

## 2. CLI commands and configuration

- [x] 2.1 Route broker commands to the Service Bus provider before SQL configuration is resolved. Add CLI entry-point tests for broker-only configuration, SQL-only configuration, and a missing setting for each broker operation.
- [x] 2.2 Add broker command parsing and validation. Test topic selection, mutually exclusive peek targets, incomplete targets, and the default, minimum, maximum, and invalid peek limits. Verify invalid arguments never reach the provider.
- [x] 2.3 Add table and JSON output and sanitized error handling. Test empty results, unavailable counts, denied access, missing targets, unsupported operations, and connectivity failures. Assert that output and diagnostics omit payloads, arbitrary properties, and secret-bearing exception text.
- [x] 2.4 Update CLI help, the CLI README, and the root tooling documentation with the commands, environment variables, access requirements, and output fields. Verify the examples match `minibus --help` and exercise the documented commands in the CLI tests or broker smoke checks.

## 3. Broker and package verification

- [x] 3.1 Extend the existing opt-in live Service Bus integration suite with uniquely named entities to verify queue, topic, and subscription discovery, reported counts, and repeated bounded peek of a queue DLQ and a subscription DLQ. Run the `LiveAzureServiceBus` category when configured and report skipped coverage otherwise.
- [x] 3.2 Run the documented listing and peek commands against the sample emulator. Record which operations and counts the emulator supports, verify the CLI diagnostics for unavailable operations, and document the observed behavior or report the environment blocker.
- [x] 3.3 Run the provider and CLI tests and the solution test suite for the cross-package change. Pack the Release solution and verify the packaged `minibus` tool resolves its provider dependency and shows the broker commands in help.
