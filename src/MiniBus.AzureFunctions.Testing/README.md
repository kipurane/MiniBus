# MiniBus.AzureFunctions.Testing

Use `MiniBusProcessorHarness` to run a sequential delivery scenario against the real Functions processor, Service Bus routing and serializer. The harness supplies a recording sender and message actions. No broker, database or Functions host is required.

## Redeliver after a failed completion

For a handler that sends one `SendReceipt` command, register the handler and the outgoing route. The example uses xUnit assertions. The package has no test framework dependency.

```csharp
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.Testing;
using MiniBus.Core.Handlers;

await using var harness = new MiniBusProcessorHarness(
    services => services.AddScoped<IHandleMessages<CreateInvoice>, CreateInvoiceHandler>(),
    routes => routes.MapCommand<SendReceipt>("receipts"),
    enableInbox: true);

var message = harness.CreateMessage(new CreateInvoice("invoice-1"), "delivery-1");
harness.Fault = op => op == ProcessorOperation.Complete ? new TimeoutException() : null;
await Assert.ThrowsAsync<TimeoutException>(() => harness.DeliverAsync(message));

harness.Fault = null;
await harness.DeliverAsync(message);
Assert.Single(harness.Dispatches);
Assert.Equal(ProcessorOperation.Complete, Assert.Single(harness.Settlements).Operation);
```

A fault runs before each send, schedule, completion or dead-letter operation. Return null for success. Only accepted operations appear in the recordings. A fault stays active until changed or cleared. Use the same envelope for duplicates.

## Control time and saga delivery

Supply `configureSagas: registry => registry.Register<OrderSaga, OrderData>()` and map the timeout with `routes.MapScheduledMessage<OrderTimeout>("timeouts")`. After delivering the starter, inspect the scheduled dispatch and choose when to deliver it.

```csharp
var timeout = Assert.Single(harness.Dispatches);
harness.Advance(timeout.DueTime!.Value - harness.UtcNow);
await harness.DeliverAsync(timeout.Message);
```

The clock starts at the Unix epoch unless you supply `start`. It drives `context.UtcNow`, injected `TimeProvider.GetUtcNow()`, relative saga timeouts, audit timestamps and delayed retries. Advancing time does not run timers or deliver messages automatically. Use `configureProcessor` for retries, endpoint names and identity mappings. Inspect the in-memory saga store via `harness.Services.GetRequiredService<ISagaPersistence>()`.

Await each delivery before starting the next. Direct transport is always enabled and the outbox is disabled. The optional sequential inbox records committed endpoint and message ID pairs. It cannot enlist saga persistence, so use separate scenarios for these modes. Use SQL and broker integration tests for atomicity, concurrency, leases and real settlement.
