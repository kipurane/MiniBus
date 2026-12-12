namespace MiniBus.Core.Sagas;

using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

public sealed class InMemorySagaPersistence : ISagaPersistence
{
    private static readonly JsonSerializerOptions CloneSerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<(Type DataType, string CorrelationId), StoredSaga> _sagas = new();

    public Task<SagaPersistenceRecord<TData>?> LoadAsync<TData>(
        string correlationId,
        CancellationToken cancellationToken = default)
        where TData : class, ISagaData, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId, nameof(correlationId));

        if (!_sagas.TryGetValue((typeof(TData), correlationId), out var storedSaga))
        {
            return Task.FromResult<SagaPersistenceRecord<TData>?>(null);
        }

        if (storedSaga.Data is not TData data)
        {
            throw new SagaPersistenceException($"Stored saga data for correlation id '{correlationId}' is not assignable to '{typeof(TData).FullName}'.");
        }

        return Task.FromResult<SagaPersistenceRecord<TData>?>(new SagaPersistenceRecord<TData>(Clone(data), storedSaga.Version.ToString()));
    }

    public Task CreateAsync<TData>(
        TData data,
        CancellationToken cancellationToken = default)
        where TData : class, ISagaData, new()
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(data.CorrelationId, nameof(ISagaData.CorrelationId));

        var key = (typeof(TData), data.CorrelationId);
        // Reject known duplicates before cloning. TryAdd handles races during the clone.
        if (_sagas.ContainsKey(key) || !_sagas.TryAdd(key, new StoredSaga(Clone(data), 1)))
        {
            throw new SagaPersistenceException($"Saga data '{typeof(TData).FullName}' with correlation id '{data.CorrelationId}' already exists.");
        }

        return Task.CompletedTask;
    }

    public Task SaveAsync<TData>(
        TData data,
        string version,
        CancellationToken cancellationToken = default)
        where TData : class, ISagaData, new()
    {
        return StoreExisting(data, version, complete: false);
    }

    public Task CompleteAsync<TData>(
        TData data,
        string version,
        CancellationToken cancellationToken = default)
        where TData : class, ISagaData, new()
    {
        data.IsCompleted = true;
        return StoreExisting(data, version, complete: true);
    }

    private Task StoreExisting<TData>(TData data, string version, bool complete)
        where TData : class, ISagaData, new()
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(data.CorrelationId, nameof(ISagaData.CorrelationId));
        ArgumentException.ThrowIfNullOrWhiteSpace(version, nameof(version));

        var key = (typeof(TData), data.CorrelationId);
        if (!_sagas.TryGetValue(key, out var storedSaga))
        {
            throw new SagaPersistenceException($"Saga data '{typeof(TData).FullName}' with correlation id '{data.CorrelationId}' does not exist.");
        }

        if (!string.Equals(version, storedSaga.Version.ToString(), StringComparison.Ordinal))
        {
            throw new SagaPersistenceException($"Saga data '{typeof(TData).FullName}' with correlation id '{data.CorrelationId}' has a stale version.");
        }

        var isCompleted = complete || data.IsCompleted;
        if (storedSaga.Data.IsCompleted && !isCompleted)
        {
            throw new SagaPersistenceException(
                $"Saga data '{typeof(TData).FullName}' with correlation id '{data.CorrelationId}' is already completed and cannot be marked incomplete.");
        }

        data.IsCompleted = isCompleted;
        var updated = new StoredSaga(Clone(data), storedSaga.Version + 1);
        if (!_sagas.TryUpdate(key, updated, storedSaga))
        {
            throw new SagaPersistenceException($"Saga data '{typeof(TData).FullName}' with correlation id '{data.CorrelationId}' has a stale version.");
        }

        return Task.CompletedTask;
    }

    private static TData Clone<TData>(TData source)
        where TData : class, ISagaData, new()
    {
        var clone = new TData();
        foreach (var property in CloneMetadata<TData>.Properties)
        {
            var value = property.GetValue(source);
            if (value is null)
            {
                property.SetValue(clone, null);
                continue;
            }

            var json = JsonSerializer.Serialize(value, property.PropertyType, CloneSerializerOptions);
            var clonedValue = JsonSerializer.Deserialize(json, property.PropertyType, CloneSerializerOptions);
            property.SetValue(clone, clonedValue);
        }

        return clone;
    }

    private static class CloneMetadata<TData>
    {
        public static readonly PropertyInfo[] Properties = typeof(TData)
            .GetProperties()
            .Where(property => property.CanRead && property.CanWrite)
            .ToArray();
    }

    // TryUpdate compares snapshot references without calling application-defined equality.
    private sealed class StoredSaga(ISagaData data, long version)
    {
        public ISagaData Data { get; } = data;
        public long Version { get; } = version;
    }
}
