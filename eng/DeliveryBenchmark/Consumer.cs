using System.Data.Common;
using System.Diagnostics;
using System.Threading.Channels;
using Azure.Messaging.ServiceBus;
using MiniBus.Core.Persistence;
using MiniBus.Core.Sagas;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;

internal sealed class Counter : ISagaData
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CorrelationId { get; set; } = "";
    public bool IsCompleted { get; set; }
    public int Effects { get; set; }
}

internal sealed class Consumer(string run, bool shared, int count,
    SqlMiniBusPersistenceSessionFactory sessions, IMessageSerializer serializer, Channel<DbConnection> pool)
{
    private readonly int[] applied = new int[count];
    private int waits;
    private long waitTicks;
    private int retries;
    private int duplicates;
    public int LockLosses;

    public int PoolWaits => waits;
    public double PoolWaitMs => Math.Round(TimeSpan.FromTicks(waitTicks).TotalMilliseconds, 2);
    public int Retries => retries;
    public int Duplicates => duplicates;

    private string Key(int index) => shared ? run : $"{run}-{index}";

    public async Task<int> ApplyAsync(ServiceBusReceivedMessage message, CancellationToken token)
    {
        var delivery = (Delivery)serializer.Deserialize(message.Body, typeof(Delivery));
        if (delivery.Run != run || (uint)delivery.Index >= count)
        {
            throw new InvalidOperationException("Unexpected delivery.");
        }
        var input = new MiniBusInboxMessage("Consumer", message.MessageId, new Dictionary<string, string>(), DateTimeOffset.UtcNow);
        for (var attempt = 0; ; attempt++)
        {
            var start = Stopwatch.GetTimestamp();
            if (!pool.Reader.TryRead(out var connection))
            {
                Interlocked.Increment(ref waits);
                connection = await pool.Reader.ReadAsync(token);
                Interlocked.Add(ref waitTicks, Stopwatch.GetElapsedTime(start).Ticks);
            }
            try
            {
                await using var transaction = await connection.BeginTransactionAsync(token);
                await using var session = sessions.CreateForTransaction(connection, transaction);
                if (!await session.TryBeginAsync(input, token))
                {
                    Interlocked.Increment(ref duplicates);
                    return delivery.Index;
                }
                var sagas = (ISagaPersistence)session;
                var key = Key(delivery.Index);
                var record = await sagas.LoadAsync<Counter>(key, token);
                if (record is null)
                {
                    await sagas.CreateAsync(new Counter { CorrelationId = key, Effects = 1 }, token);
                }
                else
                {
                    record.Data.Effects++;
                    await sagas.SaveAsync(record.Data, record.Version, token);
                }
                await session.CommitAsync(input, [], token);
                await transaction.CommitAsync(token);
                Interlocked.Increment(ref applied[delivery.Index]);
                return delivery.Index;
            }
            catch (SagaPersistenceException) when (attempt < 50)
            {
                Interlocked.Increment(ref retries);
            }
            finally
            {
                pool.Writer.TryWrite(connection);
            }
        }
    }

    public async Task<int> VerifyAndCountDuplicateEffectsAsync(MiniBusSqlPersistenceOptions options, bool fault, CancellationToken token)
    {
        var sagas = new SqlSagaPersistence(options, new SqlSagaDataSerializer(serializer));
        var effects = 0;
        foreach (var key in Enumerable.Range(0, count).Select(Key).Distinct())
        {
            var record = await sagas.LoadAsync<Counter>(key, token)
                ?? throw new InvalidOperationException("Missing saga.");
            effects += record.Data.Effects;
        }
        if (applied.Any(n => n != 1) || effects != count || duplicates != (fault ? 1 : 0) + LockLosses)
        {
            throw new InvalidOperationException($"Unexpected effects {effects}, duplicates {duplicates}, lost locks {LockLosses}.");
        }
        return effects - count;
    }
}
