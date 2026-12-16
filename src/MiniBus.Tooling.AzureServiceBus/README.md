# MiniBus.Tooling.AzureServiceBus

Read-only Azure Service Bus readers for MiniBus tooling. The inventory reader lists queues, topics, and subscriptions and reports broker-provided counts. The dead-letter reader peeks at selected message metadata in a queue or subscription DLQ.

The provider uses `Azure.Messaging.ServiceBus` and returns models from `MiniBus.Tooling.Core`. See the [CLI documentation](https://github.com/kipurane/MiniBus/tree/main/src/MiniBus.Tooling.Cli) for configuration and examples.

Queue and subscription readers check the management response for each count field because the SDK maps missing counts to zero. A missing count stays null. Custom clients supplying typed pages without an HTTP response must supply accurate counts.
