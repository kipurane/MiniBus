using MiniBus.Core.Persistence;

namespace MiniBus.AzureFunctions.Testing;

internal sealed class ScenarioInbox : IMiniBusPersistenceSessionFactory
{
    private readonly HashSet<(string Endpoint, string Id)> _committed = new();

    public ValueTask<IMiniBusPersistenceSession> CreateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IMiniBusPersistenceSession>(new Session(_committed));
    }

    private sealed class Session(HashSet<(string Endpoint, string Id)> committed) : IMiniBusPersistenceSession
    {
        public Task<bool> TryBeginAsync(MiniBusInboxMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(!committed.Contains((message.EndpointName, message.MessageId)));
        }

        public Task<bool> IsProcessedAsync(MiniBusInboxMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(committed.Contains((message.EndpointName, message.MessageId)));
        }

        public Task CommitAsync(MiniBusInboxMessage message, IReadOnlyCollection<MiniBusOutboxOperation> outboxOperations,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            committed.Add((message.EndpointName, message.MessageId));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
