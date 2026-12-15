# MiniBus.Persistence.AzureStorage

Claim-checked messages use the same configured stable identity as inline messages. Payload retention must cover the delivery and retry window. See the root README for identity registration and migration guidance.

`MiniBus.Persistence.AzureStorage` provides Azure Blob Storage persistence for MiniBus payload storage, claim-check/DataBus behavior, and audit blob writing.

It includes:

- `BlobMiniBusPayloadStore` for storing opaque MiniBus payload bytes in Blob Storage.
- `AddMiniBusAzureBlobClaimCheck` for replacing above-threshold outgoing payloads with compact claim-check messages.
- Receive-side claim-check resolution through the MiniBus Azure Functions processing pipeline.
- `BlobMiniBusAuditWriter` for optional processed-message audit records.

## Payload store and claim-check

Register Blob payload persistence first, then opt in to claim-check behavior:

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

Messages at or below the threshold stay inline. Larger outgoing `Send`, `Publish`, and `Schedule` bodies are written to Blob Storage and replaced with compact MiniBus claim-check metadata. The Azure Functions processor resolves claim-check payloads before deserialization, so handlers and sagas still receive the original message contract.

The payload store enforces a 64 MiB limit on reads and writes by default. Set `MaximumPayloadBytes` consistently across producers and receivers. Before upgrading, check pending payload sizes and retain the original prefix. Reads require the expected date partition, ID, stored ID metadata and matching byte length. Reads are tied to the checked blob version. Use separate containers and scoped credentials for different trust boundaries.

Configure payload retention to exceed the longest expected processing window, including delayed retries, scheduled delivery and SQL outbox replay. Retention sets expiry metadata. Applications own cleanup of payloads and audit blobs, including orphaned payloads when an upload succeeds and SQL rolls back.

When a handler processes a claim-checked input, MiniBus evaluates each new outgoing body against the threshold independently. Inline messages carry no claim-check reference. Larger messages get their own reference. A delayed retry of the original input keeps its original reference.

## Audit blobs

Register audit writing separately:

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

Audit records are written before final completion or dead-letter settlement. They include message identity, correlation metadata, headers, outcome, retry/dead-letter metadata, and inline body or claim-check reference context. Audit write failures are fail-closed: MiniBus treats them as processing failures rather than silently completing messages expected to be audited.

Use the options overload when the application owns Azure SDK client configuration. With the default registrations, MiniBus normally reuses the resulting `BlobContainerClient` for the service provider lifetime.

`MiniBus.Persistence.AzureStorage.Tests` can run Blob Storage integration coverage through Testcontainers-backed Azurite when Podman is available, or against a live storage account when `MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING` is set.

See the [Podman test setup](../../README.md#sql-integration-tests) for the macOS socket configuration and full-suite command.

Automatic Azure Storage provisioning is future work.
