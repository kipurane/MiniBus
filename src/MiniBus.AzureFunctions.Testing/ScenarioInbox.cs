using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;

namespace MiniBus.AzureFunctions.Testing;

internal sealed class ScenarioInbox : IMiniBusPersistenceSessionFactory
{
    private readonly ISagaPersistence _sagas;
    private readonly HashSet<(string Endpoint, string Id)> _committed = new();

    public ScenarioInbox(ISagaPersistence sagas)
    {
        _sagas = sagas;
    }

    public ValueTask<IMiniBusPersistenceSession> CreateAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult<IMiniBusPersistenceSession>(new Session(this));

    private sealed class Session : IMiniBusPersistenceSession, ISagaPersistence
    {
        private readonly ScenarioInbox _inbox;

        public Session(ScenarioInbox inbox)
        {
            _inbox = inbox;
        }

        public Task<SagaPersistenceRecord<T>?> LoadAsync<T>(string correlationId, CancellationToken token)
            where T : class, ISagaData, new() => _inbox._sagas.LoadAsync<T>(correlationId, token);

        public Task CreateAsync<T>(T data, CancellationToken token)
            where T : class, ISagaData, new() => _inbox._sagas.CreateAsync(data, token);

        public Task SaveAsync<T>(T data, string version, CancellationToken token)
            where T : class, ISagaData, new() => _inbox._sagas.SaveAsync(data, version, token);

        public Task CompleteAsync<T>(T data, string version, CancellationToken token)
            where T : class, ISagaData, new() => _inbox._sagas.CompleteAsync(data, version, token);

        public Task<bool> IsProcessedAsync(MiniBusInboxMessage message, CancellationToken cancellationToken = default)
            => Task.FromResult(_inbox._committed.Contains((message.EndpointName, message.MessageId)));

        public async Task<bool> TryBeginAsync(MiniBusInboxMessage message, CancellationToken cancellationToken = default)
            => !await IsProcessedAsync(message, cancellationToken);

        public Task CommitAsync(MiniBusInboxMessage message, IReadOnlyCollection<MiniBusOutboxOperation> outboxOperations,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _inbox._committed.Add((message.EndpointName, message.MessageId));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
