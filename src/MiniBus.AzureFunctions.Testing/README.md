# MiniBus.AzureFunctions.Testing

Use a fresh `ProcessorHarness` per test to exercise the Functions processor without a running host or broker. Install `MiniBus.AzureFunctions.Testing` in a .NET 10 test project. For direct handler tests use `MiniBus.Testing`.

## Redeliver a committed message

This xUnit example models a handler that publishes one event.

```csharp
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.Testing;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using Xunit;

public record Start(string Key) : ICommand;
public record Finished(string Key) : IEvent;

public class Handler : IHandleMessages<Start>
{
    public Task Handle(Start message, MiniBusContext context, CancellationToken token)
        => context.Publish(new Finished(message.Key), token);
}

public class DeliveryTests
{
    [Fact]
    public async Task DuplicateCompletesTwiceAndPublishesOnce()
    {
        await using var harness = new ProcessorHarness(scenario =>
        {
            scenario.EnableInbox = true;
            scenario.Services.AddScoped<IHandleMessages<Start>, Handler>();
            scenario.Routes.MapEvent<Finished>("events");
        });

        var message = harness.CreateMessage(new Start("A"));
        await harness.DeliverAsync(message);
        Assert.Single(harness.Broker.Settlements);
        var sent = Assert.Single(harness.Broker.Dispatches);
        Assert.Null(sent.Failure);
        Assert.Equal("A", harness.ReadBody<Finished>(sent.Message).Key);

        await harness.DeliverAsync(message);
        Assert.Same(sent, Assert.Single(harness.Broker.Dispatches));
        Assert.Equal(2, harness.Broker.Settlements.Count);
        Assert.All(harness.Broker.Settlements, attempt =>
        {
            Assert.Null(attempt.Failure);
            Assert.Null(attempt.DeadLetterReason);
        });
    }
}
```

## Control delivery order

- Register sagas with `scenario.Sagas.Register<Workflow, State>()` and map timeout destinations with `scenario.Routes.MapScheduledMessage<Timeout>("timeouts")`. Each harness keeps its own in-memory saga state.
- Set `scenario.StartTime` or start at the Unix epoch. Use `harness.Advance(delay)` to advance processor time, including relative saga and delayed retry deadlines. Handlers can read `context.Clock.GetUtcNow()`. Wall-clock timers and application calls to `DateTimeOffset.UtcNow` still use real time.
- Inspect a scheduled dispatch's `DueTime`. Deliver its `Message` explicitly when ready. Advancing time never delivers messages. Await one delivery at a time.
- Set `scenario.ConfigureProcessor` to configure identities, endpoint and retries. Map delayed retry routes as in production. The harness owns clock, persistence and saga switches.
- To control a shared immediate retry budget, construct it inside `ConfigureProcessor` with `new ImmediateRetryBudget(1, TimeSpan.FromMinutes(1), options.Clock)` and assign it to `options.Recoverability.ImmediateRetryBudget`. Set `options.Recoverability.ImmediateRetries` to a positive count. Omitting the clock uses system time.
- Use `harness.Broker.FailNext(BrokerOperation.Complete, new TimeoutException())` before delivery to simulate lost settlement. Failures queue separately for Send (including publish), Schedule, Complete and DeadLetter. Both lists include failed attempts. Inspect `Failure` before counting successes.

The optional inbox remembers committed endpoint and message IDs. If a raw `ServiceBusMessage` has no transport ID, the harness assigns a stable ID for that object within the scenario without modifying it. Reuse the same object for redelivery or set an explicit ID when constructing separate copies. Without it, redelivery runs handlers again. Sends and saga writes are immediate. Use integration tests for SQL rollback, durable outbox, broker locks and concurrency.

See the [processor scenarios](https://github.com/kipurane/MiniBus/blob/main/tests/MiniBus.AzureFunctions.Tests/ProcessorHarnessTests.cs) for retry and saga examples.
