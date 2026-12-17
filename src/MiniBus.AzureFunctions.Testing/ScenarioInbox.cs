using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;

namespace MiniBus.AzureFunctions.Testing;

internal sealed class ScenarioInbox(ISagaPersistence sagas) : IMiniBusPersistenceSessionFactory
{
    private readonly ISagaPersistence _sagas = sagas;
    private readonly HashSet<(string Endpoint, string Id)> _committed = new();

    public ValueTask<IMiniBusPersistenceSession> CreateAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult<IMiniBusPersistenceSession>(new Session(this));

    private sealed class Session(ScenarioInbox inbox) : IMiniBusPersistenceSession, ISagaPersistence
    {
        public Task<SagaPersistenceRecord<T>?> LoadAsync<T>(string correlationId, CancellationToken token)
            where T : class, ISagaData, new() => inbox._sagas.LoadAsync<T>(correlationId, token);

        public Task CreateAsync<T>(T data, CancellationToken token)
            where T : class, ISagaData, new() => inbox._sagas.CreateAsync(data, token);

        public Task SaveAsync<T>(T data, string version, CancellationToken token)
            where T : class, ISagaData, new() => inbox._sagas.SaveAsync(data, version, token);

        public Task CompleteAsync<T>(T data, string version, CancellationToken token)
            where T : class, ISagaData, new() => inbox._sagas.CompleteAsync(data, version, token);

        public Task<bool> IsProcessedAsync(MiniBusInboxMessage message, CancellationToken cancellationToken = default)
            => Task.FromResult(inbox._committed.Contains((message.EndpointName, message.MessageId)));

        public async Task<bool> TryBeginAsync(MiniBusInboxMessage message, CancellationToken cancellationToken = default)
            => !await IsProcessedAsync(message, cancellationToken);

        public Task CommitAsync(MiniBusInboxMessage message, IReadOnlyCollection<MiniBusOutboxOperation> outboxOperations,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            inbox._committed.Add((message.EndpointName, message.MessageId));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
