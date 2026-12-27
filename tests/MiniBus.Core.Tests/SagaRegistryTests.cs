using MiniBus.Core.Contracts;
using MiniBus.Core.Sagas;
using Xunit;

namespace MiniBus.Core.Tests;

public sealed class SagaRegistryTests
{
    [Fact]
    public void Lookup_ReusesDistinctFallbacksUntilExactRegistration()
    {
        var registry = new SagaRegistry();
        var first = registry.Register<OverlappingSaga, State>();
        var second = registry.Register<Workflow<Base>, State>();
        var matches = registry.GetDefinitionsForMessage(typeof(Derived));
        Assert.Equal([first, second], matches);
        Assert.Same(matches, registry.GetDefinitionsForMessage(typeof(Derived)));

        var exact = registry.Register<Workflow<Derived>, State>();
        Assert.Same(exact, Assert.Single(registry.GetDefinitionsForMessage(typeof(Derived))));
        Assert.Equal([first, second], matches);
    }

    [Fact]
    public void Lookup_EvictsAtCapacityAndRecomputesMatches()
    {
        var registry = new SagaRegistry();
        var definition = registry.Register<Workflow<Base>, State>();
        var original = registry.GetDefinitionsForMessage(typeof(Derived));
        Assert.Same(definition, Assert.Single(original));
        var type = typeof(int);
        for (var i = 0; i < 63; i++)
        {
            var miss = registry.GetDefinitionsForMessage(type);
            Assert.Empty(miss);
            Assert.Same(miss, registry.GetDefinitionsForMessage(type));
            type = type.MakeArrayType();
        }

        Assert.Same(original, registry.GetDefinitionsForMessage(typeof(Derived)));
        Assert.Empty(registry.GetDefinitionsForMessage(type));
        var refreshed = registry.GetDefinitionsForMessage(typeof(Derived));
        Assert.NotSame(original, refreshed);
        Assert.Same(definition, Assert.Single(refreshed));
    }

    [Fact]
    public async Task Lookup_ConcurrentReadersObserveRegistrationsAfterCachedMiss()
    {
        var registry = new SagaRegistry();
        registry.Register<Workflow<Unrelated>, State>();
        Assert.Empty(registry.GetDefinitionsForMessage(typeof(Derived)));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readers = Enumerable.Range(0, 8).Select(async _ =>
        {
            await start.Task;
            for (var i = 0; i < 100; i++)
            {
                var matches = registry.GetDefinitionsForMessage(typeof(Derived));
                Assert.True(matches.Count <= 1);
                if (matches.Count == 1)
                {
                    Assert.Equal(typeof(Workflow<Base>), matches[0].SagaType);
                }
            }
        }).ToArray();

        start.SetResult();
        var definition = registry.Register<Workflow<Base>, State>();
        Assert.Same(definition, Assert.Single(registry.GetDefinitionsForMessage(typeof(Derived))));
        await Task.WhenAll(readers);
        Assert.Same(definition, Assert.Single(registry.GetDefinitionsForMessage(typeof(Derived))));
    }

    [Fact]
    public async Task Lookup_InFlightMissCannotPopulateNewSnapshot()
    {
        var registry = new SagaRegistry();
        registry.Register<Workflow<Unrelated>, State>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var type = new PausingType(typeof(Derived), entered, resume);
        var pending = Task.Run(() => registry.GetDefinitionsForMessage(type));
        SagaDefinition definition;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            definition = registry.Register<Workflow<Base>, State>();
        }
        finally
        {
            resume.Set();
        }

        Assert.Empty(await pending);
        Assert.Same(definition, Assert.Single(registry.GetDefinitionsForMessage(type)));
    }

    // Pause the first dictionary read after the lookup has captured its snapshot.
    private sealed class PausingType(Type type, TaskCompletionSource entered, ManualResetEventSlim resume)
        : System.Reflection.TypeDelegator(type)
    {
        public override int GetHashCode()
        {
            if (entered.TrySetResult() && !resume.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException();
            }

            return base.GetHashCode();
        }
    }

    private interface ITagged : IMessage;
    private class Base : IMessage;
    private sealed class Derived : Base, ITagged;
    private sealed class Unrelated : IMessage;

    private sealed class OverlappingSaga : MiniBusSaga<State>
    {
        public override void ConfigureHowToFindSaga(SagaMapper<State> mapper) =>
            mapper.StartsWith<Base>(_ => "base").StartsWith<ITagged>(_ => "tag");
    }

    private sealed class Workflow<T> : MiniBusSaga<State> where T : IMessage
    {
        public override void ConfigureHowToFindSaga(SagaMapper<State> mapper) =>
            mapper.StartsWith<T>(_ => "key");
    }

    private sealed class State : ISagaData
    {
        public Guid Id { get; set; }
        public string CorrelationId { get; set; } = "";
        public bool IsCompleted { get; set; }
    }
}
