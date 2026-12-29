using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using MiniBus.AzureFunctions.DependencyInjection;
using MiniBus.AzureFunctions.Processing;
using MiniBus.AzureServiceBus.IntegrationTests;
using MiniBus.AzureServiceBus.TransportMessageMapping;
using MiniBus.Core.Context;
using MiniBus.Core.Contracts;
using MiniBus.Core.Handlers;
using MiniBus.Core.Recoverability;
using MiniBus.Core.Serialization;
using Xunit.Abstractions;

namespace MiniBus.AcceptanceTests;

internal static class BatchReceiveScenario
{
    private const string Queue = "batch-test-queue";
    private enum Fault { None, Once, Always }

    private static readonly Fault[] Workload =
    [
        Fault.None, Fault.Once, Fault.Always, Fault.None,
        Fault.None, Fault.Once, Fault.Always, Fault.None,
        Fault.None, Fault.Once, Fault.Always, Fault.None
    ];

    public static async Task CompareAsync(ServiceBusClient client, TimeSpan timeout, ITestOutputHelper output)
    {
        await using var sender = client.CreateSender(Queue);
        await using var receiver = client.CreateReceiver(Queue);
        await using var failures = client.CreateReceiver(Queue, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter });
        var serializer = new SystemTextJsonMessageSerializer();
        var factory = new AzureServiceBusMessageFactory(serializer);
        var attempts = new List<(int Index, Handler Scope)>();
        var services = new ServiceCollection();
        services.AddSingleton<IMessageSerializer>(serializer);
        services.AddScoped<IHandleMessages<Work>>(_ => new Handler(attempts));
        services.AddMiniBusAzureFunctions(options =>
        {
            options.EndpointName = Queue;
            options.Recoverability.ImmediateRetries = 1;
        });
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var processor = provider.GetRequiredService<MiniBusProcessor>();

        // Warm the link and processing paths before measuring both limits.
        await RunPassAsync(1);
        await RunPassAsync(1);
        await RequireMixedReceiveAsync(() => RunPassAsync(4));

        async Task<bool> RunPassAsync(int limit)
        {
            attempts.Clear();
            var messages = Workload.Select((fault, i) =>
                factory.CreateMessage(new Work(i, fault), typeof(Work))).ToArray();
            await sender.SendMessagesAsync(messages);
            var pending = messages.Select((message, index) => (message.MessageId, index))
                .ToDictionary(pair => pair.MessageId, pair => pair.index);
            var sizes = new List<int>();
            var mixedGroup = false;
            var margin = TimeSpan.MaxValue;
            var timer = Stopwatch.StartNew();
            while (pending.Count > 0)
            {
                var group = await receiver.ReceiveMessagesAsync(limit, timeout);
                Assert.InRange(group.Count, 1, limit);
                sizes.Add(group.Count);
                var faults = group.Select(m => Workload[pending[m.MessageId]]).ToHashSet();
                mixedGroup |= faults.SetEquals([Fault.None, Fault.Once, Fault.Always]);
                foreach (var message in group)
                {
                    Assert.True(pending.Remove(message.MessageId, out var index));
                    var before = attempts.Count;
                    var actions = new ReceiverMessageActions(receiver);
                    await processor.ProcessAsync(message, actions);
                    var remaining = message.LockedUntil - DateTimeOffset.UtcNow;
                    Assert.True(remaining > TimeSpan.Zero);
                    if (remaining < margin)
                    {
                        margin = remaining;
                    }

                    Assert.Equal(Workload[index] == Fault.Always ? 0 : 1, actions.CompletedMessageCount);
                    Assert.Equal(Workload[index] == Fault.None ? 1 : 2, attempts.Count - before);
                    Assert.All(attempts.Skip(before), attempt =>
                    {
                        Assert.Equal(index, attempt.Index);
                        Assert.True(attempt.Scope.Disposed);
                    });
                }
            }

            timer.Stop();
            output.WriteLine($"limit {limit}, sizes [{string.Join(",", sizes)}], elapsed {timer.Elapsed.TotalMilliseconds:F1} ms, minimum lock {margin.TotalMilliseconds:F1} ms");
            Assert.Equal(attempts.Count, attempts.Select(a => a.Scope).Distinct().Count());
            var expected = messages.Where((_, i) => Workload[i] == Fault.Always).Select(m => m.MessageId).ToHashSet();
            while (expected.Count > 0)
            {
                var failure = await failures.ReceiveMessageAsync(timeout);
                Assert.NotNull(failure);
                Assert.Equal(RecoverabilityDecisionMaker.RetriesExhaustedDeadLetterReason, failure.DeadLetterReason);
                Assert.True(expected.Remove(failure.MessageId));
                await failures.CompleteMessageAsync(failure);
            }

            return mixedGroup;
        }
    }

    internal static async Task RequireMixedReceiveAsync(Func<Task<bool>> runPass)
    {
        // A receive limit is only an upper bound. Retry only fully settled passes.
        const int maxPasses = 3;
        for (var pass = 1; pass <= maxPasses; pass++)
        {
            if (await runPass())
            {
                return;
            }
        }

        Assert.Fail($"No receive contained all three outcomes after {maxPasses} fully drained passes.");
    }

    private sealed record Work(int Index, Fault Fault) : ICommand;

    private sealed class Handler(List<(int Index, Handler Scope)> attempts) : IHandleMessages<Work>, IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;

        public async Task Handle(Work message, MiniBusContext context, CancellationToken cancellationToken)
        {
            var first = attempts.All(a => a.Index != message.Index);
            attempts.Add((message.Index, this));
            await Task.Delay(20, cancellationToken);
            if (message.Fault == Fault.Always || (message.Fault == Fault.Once && first))
            {
                throw new InvalidOperationException("Simulated dependency failure.");
            }
        }
    }
}
