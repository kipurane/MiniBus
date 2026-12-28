using MiniBus.Core.Persistence;

namespace MiniBus.Persistence.Sql;

public sealed class SqlMiniBusOutboxDispatcher
{
    private readonly ISqlMiniBusOutboxStore _store;
    private readonly IMiniBusOutboxDispatcher _dispatcher;
    private readonly MiniBusSqlPersistenceOptions _options;
    private readonly SqlMiniBusOutboxMetrics _metrics;

    public SqlMiniBusOutboxDispatcher(
        ISqlMiniBusOutboxStore store,
        IMiniBusOutboxDispatcher dispatcher,
        MiniBusSqlPersistenceOptions options)
        : this(store, dispatcher, options, new SqlMiniBusOutboxMetrics())
    {
    }

    internal SqlMiniBusOutboxDispatcher(
        ISqlMiniBusOutboxStore store,
        IMiniBusOutboxDispatcher dispatcher,
        MiniBusSqlPersistenceOptions options,
        SqlMiniBusOutboxMetrics metrics)
    {
        _store = store;
        _dispatcher = dispatcher;
        _options = options;
        _metrics = metrics;
    }

    public async Task<int> DispatchPendingAsync(CancellationToken cancellationToken = default)
    {
        return await DispatchPendingBatchesAsync(maxBatches: 1, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> DispatchPendingBatchesAsync(
        int maxBatches,
        CancellationToken cancellationToken = default)
    {
        var dispatched = 0;

        if (maxBatches <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxBatches),
                maxBatches,
                "The maximum number of SQL outbox dispatch batches must be greater than zero.");
        }

        for (var batchAttemptCount = 0; batchAttemptCount < maxBatches; batchAttemptCount++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await DispatchPendingBatchAsync(cancellationToken).ConfigureAwait(false);
            dispatched += result.DispatchedCount;

            if (result.ClaimedCount == 0 || result.FailedCount > 0)
            {
                break;
            }
        }

        return dispatched;
    }

    internal async Task<SqlMiniBusOutboxDispatchResult> DispatchPendingBatchAsync(
        CancellationToken cancellationToken = default)
    {
        var concurrency = _options.DispatcherMaxConcurrency;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(concurrency, nameof(_options.DispatcherMaxConcurrency));

        var batchScope = _metrics.StartBatch();
        var claimedCount = 0;
        var dispatched = 0;
        var failed = 0;

        try
        {
            var claim = await ClaimBatchAsync(cancellationToken).ConfigureAwait(false);
            claimedCount = claim.ClaimedCount;
            failed = claim.FailedCount;
            claim.ThrowIfAllFailed();

            if (concurrency == 1)
            {
                foreach (var operation in claim.Operations)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await DispatchOneAsync(operation).ConfigureAwait(false);
                }
            }
            else
            {
                var options = new ParallelOptions
                {
                    CancellationToken = cancellationToken,
                    MaxDegreeOfParallelism = concurrency
                };
                // A sibling's status error stops new work but must not cancel in-flight status writes.
                await Parallel.ForEachAsync(claim.Operations, options,
                    (operation, _) => DispatchOneAsync(operation)).ConfigureAwait(false);
            }

            async ValueTask DispatchOneAsync(MiniBusOutboxStoredOperation operation)
            {
                var operationScope = _metrics.StartOperation();
                bool recorded;
                try
                {
                    await _dispatcher.DispatchAsync(operation, cancellationToken).ConfigureAwait(false);
                    recorded = await _store.TryMarkDispatchedAsync(operation.Id, operation.AttemptCount, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    Interlocked.Increment(ref failed);
                    var outcome = SqlMiniBusOutboxDispatchOutcomes.Failed;
                    try
                    {
                        if (!await _store.TryMarkFailedAsync(operation.Id, operation.AttemptCount, exception, cancellationToken)
                                .ConfigureAwait(false))
                        {
                            outcome = SqlMiniBusOutboxDispatchOutcomes.ClaimLost;
                        }
                    }
                    finally
                    {
                        _metrics.RecordOperation(operation, operationScope, outcome);
                    }

                    return;
                }

                if (recorded)
                {
                    Interlocked.Increment(ref dispatched);
                    _metrics.RecordOperation(operation, operationScope, SqlMiniBusOutboxDispatchOutcomes.Succeeded);
                }
                else
                {
                    Interlocked.Increment(ref failed);
                    _metrics.RecordOperation(operation, operationScope, SqlMiniBusOutboxDispatchOutcomes.ClaimLost);
                }
            }

            var batchOutcome = claimedCount == 0
                ? SqlMiniBusOutboxDispatchOutcomes.Empty
                : failed > 0
                    ? SqlMiniBusOutboxDispatchOutcomes.Failed
                    : SqlMiniBusOutboxDispatchOutcomes.Succeeded;

            _metrics.RecordBatch(
                batchScope,
                claimedCount,
                dispatched,
                failed,
                batchOutcome);

            return new SqlMiniBusOutboxDispatchResult(
                claimedCount,
                dispatched,
                failed);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _metrics.RecordBatch(
                batchScope,
                claimedCount,
                dispatched,
                failed,
                SqlMiniBusOutboxDispatchOutcomes.Failed);
            throw;
        }
    }

    private async Task<SqlMiniBusOutboxClaimResult> ClaimBatchAsync(CancellationToken cancellationToken)
    {
        if (_store is ISqlMiniBusOutboxBatchStore batchStore)
        {
            return await batchStore.ClaimBatchAsync(_options.DispatcherBatchSize, cancellationToken)
                .ConfigureAwait(false);
        }

        var operations = await _store.ClaimPendingAsync(_options.DispatcherBatchSize, cancellationToken)
            .ConfigureAwait(false);
        return new SqlMiniBusOutboxClaimResult(operations, FailedCount: 0, FirstFailure: null);
    }
}
