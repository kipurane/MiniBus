# MiniBus.Tooling.Core

Provider-neutral contracts for MiniBus operational tooling.

This package defines read models, filters, timeline fragments, reader interfaces, and explicit action contracts that can be shared by CLI, API, and future UI front doors. It intentionally has no SQL, Azure Service Bus, logging, or UI dependencies.

## Export an endpoint catalog

Reference MiniBus.Tooling.Core in a local exporter. With MiniBus.AzureFunctions, call discovery after configuring each worker's service collection and before building a host. For example, reference both sample worker projects and supply their normal configuration.

```csharp
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.Tooling.Core;
using Billing = MiniBus.Samples.Billing.FunctionApp.Program;
using Inventory = MiniBus.Samples.Inventory.FunctionApp.Program;

var billing = Billing.ConfigureServices(new ServiceCollection(), configuration);
var inventory = Inventory.ConfigureServices(new ServiceCollection(), configuration);
var json = MiniBusEndpointCatalog.Export([
    billing.DescribeMiniBusEndpoint("dev"),
    inventory.DescribeMiniBusEndpoint("dev")
]);
await File.WriteAllTextAsync("catalog.json", json);
var endpoints = MiniBusEndpointCatalog.Load(json);
```

Each version 1 document contains a `replicas` array. Include one declaration per replica. Producers can construct `MiniBus.Core.Discovery.MiniBusEndpointDeclaration` directly with empty inputs and handlers. Loading groups exact environment and endpoint names. Compare `Variants` when `HasConflict` is true. Collection order does not affect the comparison.

Discovery reads instance registrations for processor options, endpoint validation, route tables and saga registries. Register stable primary identities for all catalog messages. Closed handler registrations expose type names or the label `factory` for opaque factories. Open generic handler registrations are rejected. Register hosted dispatchers by type or instance. Dispatcher kind distinguishes a hosted service from a named external owner. Persistence describes the MiniBus inbox and outbox only. Routes describe configured mappings, including local input mappings. They do not prove traffic or include implicit scheduling and retry fallbacks.

Use public labels only. Labels accept 1–256 letters, digits or characters from `._+/-`. Dispatcher names also accept internal spaces. Connection settings and message data are never read from services. Labels cannot reliably distinguish a bare credential from a public identifier. Review declarations before sharing and keep the file outside the web root.

### Add business context

Upgrade readers before using the two-argument exporter. It writes version 2 with a separate `metadata` array. The original exporter still writes version 1 and the new reader accepts both versions.

```csharp
var worker = billing.DescribeMiniBusEndpoint("dev");
var annotated = MiniBusEndpointCatalog.Export(
    [worker, inventory.DescribeMiniBusEndpoint("dev")],
    [new MiniBusEndpointMetadata(worker.Environment, worker.Endpoint,
        Context: "Sales", Description: "Issues invoices.", Owner: "Payments", Tags: ["invoices"])]);
await File.WriteAllTextAsync("catalog.json", annotated);
```

Supply at most one entry per exact environment and endpoint pair. Unknown targets and duplicates invalidate the file. Context, description, owner and tags are independently optional. Each uses the public label rules above with internal spaces allowed. Changing the context affects only catalog presentation. Routing, persistence keys and access permissions stay the same.
