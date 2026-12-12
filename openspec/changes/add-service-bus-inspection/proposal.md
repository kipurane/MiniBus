# Proposal

## Why

MiniBus tooling can show that an outbox operation was dispatched, but operators still need to check Azure Service Bus to see whether messages are waiting or were dead-lettered. Adding broker inspection to the CLI gives operators a scriptable way to answer that question alongside the existing SQL commands.

## What Changes

- Add opt-in CLI commands to list queues, topics, and subscriptions and report active and dead-letter message counts for queues and subscriptions where available.
- Add bounded dead-letter queue (DLQ) peek for a named queue or topic subscription. Both table and JSON output will show selected message metadata.
- Allow Azure Service Bus configuration independently of SQL and distinguish missing configuration, unavailable broker capabilities, denied access, and empty results.
- Provide an Azure Service Bus tooling provider over shared tooling contracts.

## Capabilities

### New Capabilities

### Modified Capabilities

- `tooling-local-operations` gains read-only Service Bus entity inspection and DLQ peek through the CLI.

## Impact

- Adds broker read contracts in `MiniBus.Tooling.Core`, an Azure SDK-backed provider in `MiniBus.Tooling.AzureServiceBus`, and commands, configuration, and help in `MiniBus.Tooling.Cli`.
- Adds focused CLI and provider tests and extends opt-in live Azure Service Bus coverage.
- The first release is CLI-only. Web integration, broker timeline correlation, and actions such as resubmission stay deferred.
