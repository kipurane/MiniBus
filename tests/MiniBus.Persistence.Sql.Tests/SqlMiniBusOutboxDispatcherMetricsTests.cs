using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using MiniBus.Core.Contracts;
using MiniBus.Core.Persistence;
using Xunit;

namespace MiniBus.Persistence.Sql.Tests;

[Collection(nameof(SqlOutboxMetricsCollection))]
public sealed class SqlMiniBusOutboxDispatcherMetricsTests
{
    [Fact]
    public async Task SampleAsync_SkipsUnobservedSqlAndPropagatesFailuresWithoutPublishing()
    {
        var calls = 0;
        var health = new SqlMiniBusOutboxHealth(new MiniBusSqlPersistenceOptions
        {
            ConnectionFactory = () =>
            {
                calls++;
                throw new InvalidOperationException("offline");
            }
        });
        await health.SampleAsync();
        Assert.Equal(0, calls);
        using var listener = new RecordingMeterListener("MiniBus.Persistence.Sql");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => health.SampleAsync(new CancellationToken(true)));
        Assert.Equal(0, calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => health.SampleAsync());
        Assert.Equal(1, calls);
        Assert.Empty(listener.Measurements);
    }

    [Fact]
    public async Task DispatchPendingAsync_EmitsBatchAndOperationMetrics()
    {
        using var metrics = new RecordingMeterListener(SqlMiniBusOutboxMetrics.MeterName);
        var operations = new[]
        {
            CreateOperation(MiniBusOutboxOperationKind.Send),
            CreateOperation(MiniBusOutboxOperationKind.Publish)
        };
        var store = new RecordingOutboxStore(operations);
        var dispatcher = new RecordingOutboxDispatcher
        {
            FailingOperationId = operations[1].Id
        };
        var outboxDispatcher = new SqlMiniBusOutboxDispatcher(
            store,
            dispatcher,
            new MiniBusSqlPersistenceOptions { DispatcherBatchSize = 10 },
            new SqlMiniBusOutboxMetrics());

        var dispatched = await outboxDispatcher.DispatchPendingAsync();

        Assert.Equal(1, dispatched);
        Assert.Equal(10, store.BatchSize);
        Assert.Contains(operations[0].Id, store.DispatchStatusAttempts);
        Assert.Contains(operations[1].Id, store.Failed);

        var batch = Assert.Single(metrics.Measurements, measurement =>
            measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchBatchesInstrumentName);
        Assert.Equal(1L, batch.Value);
        Assert.Equal(SqlMiniBusOutboxMetrics.MeterName, batch.MeterName);
        Assert.Equal(SqlMiniBusOutboxMetrics.BatchUnit, batch.Unit);

        var batchDuration = Assert.Single(metrics.Measurements, measurement =>
            measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchBatchDurationInstrumentName);
        Assert.Equal(SqlMiniBusOutboxMetrics.DurationUnit, batchDuration.Unit);
        Assert.True((double)batchDuration.Value >= 0);

        Assert.Contains(metrics.Measurements, measurement =>
            measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationsInstrumentName
            && Equals(measurement.Value, 2L)
            && (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome] == "claimed");
        Assert.Contains(metrics.Measurements, measurement =>
            measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationsInstrumentName
            && Equals(measurement.Value, 1L)
            && (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome] == SqlMiniBusOutboxDispatchOutcomes.Succeeded);
        Assert.Contains(metrics.Measurements, measurement =>
            measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationsInstrumentName
            && Equals(measurement.Value, 1L)
            && (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome] == SqlMiniBusOutboxDispatchOutcomes.Failed);

        var operationDurations = metrics.Measurements
            .Where(measurement => measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationDurationInstrumentName)
            .ToArray();
        Assert.Equal(2, operationDurations.Length);
        Assert.Contains(operationDurations, measurement =>
            (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusOutboxOperationKind] == MiniBusOutboxOperationKind.Send.ToString()
            && (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome] == SqlMiniBusOutboxDispatchOutcomes.Succeeded);
        Assert.Contains(operationDurations, measurement =>
            (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusOutboxOperationKind] == MiniBusOutboxOperationKind.Publish.ToString()
            && (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome] == SqlMiniBusOutboxDispatchOutcomes.Failed);
        Assert.All(operationDurations, measurement =>
        {
            Assert.False(measurement.Tags.ContainsKey("minibus.sql_outbox.row_id"));
            Assert.False(measurement.Tags.ContainsKey("minibus.outgoing_message_id"));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DispatchPendingAsync_LostClaimCountsOneFailureAndNoSuccess(bool sendFails)
    {
        using var metrics = new RecordingMeterListener(SqlMiniBusOutboxMetrics.MeterName);
        var operation = CreateOperation(MiniBusOutboxOperationKind.Send) with { AttemptCount = 7 };
        var store = new RecordingOutboxStore(new[] { operation }) { RejectStatus = true };
        var transport = new RecordingOutboxDispatcher { FailingOperationId = sendFails ? operation.Id : null };
        var dispatcher = new SqlMiniBusOutboxDispatcher(store, transport, new MiniBusSqlPersistenceOptions());

        var result = await dispatcher.DispatchPendingBatchAsync();

        Assert.Equal(new SqlMiniBusOutboxDispatchResult(1, 0, 1), result);
        Assert.Equal(operation.AttemptCount, Assert.Single(store.StatusAttempts));
        Assert.Equal(operation.Id, Assert.Single(sendFails ? store.Failed : store.DispatchStatusAttempts));
        const string outcome = SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome;
        const string kind = SqlMiniBusOutboxMetricTags.MiniBusOutboxOperationKind;
        var perOperation = metrics.Measurements.Where(m => m.Tags.ContainsKey(kind)).ToArray();
        Assert.Equal(2, perOperation.Length);
        Assert.Single(perOperation, m => m.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationDurationInstrumentName);
        Assert.Single(perOperation, m => m.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationsInstrumentName
            && Equals(m.Value, 1L));
        Assert.All(perOperation, m =>
        {
            Assert.Equal(2, m.Tags.Count);
            Assert.Equal("claim_lost", m.Tags[outcome]);
        });
        Assert.DoesNotContain(metrics.Measurements, m => Equals(m.Tags[outcome], "succeeded"));
        Assert.Single(metrics.Measurements, m => m.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationsInstrumentName
            && Equals(m.Tags[outcome], "failed") && Equals(m.Value, 1L));
        Assert.Single(metrics.Measurements, m => m.InstrumentName == SqlMiniBusOutboxMetrics.DispatchBatchesInstrumentName
            && Equals(m.Tags[outcome], "failed"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task DispatchPendingAsync_ClaimDecodeFailuresAppearInBatchMetrics(int validCount)
    {
        using var metrics = new RecordingMeterListener(SqlMiniBusOutboxMetrics.MeterName);
        var operations = Enumerable.Range(0, validCount)
            .Select(_ => CreateOperation(MiniBusOutboxOperationKind.Send)).ToArray();
        var store = new RecordingOutboxStore(operations) { ClaimFailureCount = 1 };
        var dispatcher = new SqlMiniBusOutboxDispatcher(
            store, new RecordingOutboxDispatcher(), new MiniBusSqlPersistenceOptions());

        if (validCount == 0)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchPendingAsync());
        }
        else
        {
            Assert.Equal(validCount, await dispatcher.DispatchPendingAsync());
        }

        var batch = Assert.Single(metrics.Measurements, measurement =>
            measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchBatchesInstrumentName);
        Assert.Equal(SqlMiniBusOutboxDispatchOutcomes.Failed,
            batch.Tags[SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome]);
        Assert.Contains(metrics.Measurements, measurement =>
            measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationsInstrumentName
            && Equals(measurement.Value, (long)validCount + 1)
            && (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome] == "claimed");
        Assert.Contains(metrics.Measurements, measurement =>
            measurement.InstrumentName == SqlMiniBusOutboxMetrics.DispatchOperationsInstrumentName
            && Equals(measurement.Value, 1L)
            && !measurement.Tags.ContainsKey(SqlMiniBusOutboxMetricTags.MiniBusOutboxOperationKind)
            && (string?)measurement.Tags[SqlMiniBusOutboxMetricTags.MiniBusSqlOutboxDispatchOutcome]
                == SqlMiniBusOutboxDispatchOutcomes.Failed);
    }

    [Fact]
    public async Task DispatchPendingAsync_CompletesWithoutMetricsListener()
    {
        var operation = CreateOperation(MiniBusOutboxOperationKind.Send);
        var store = new RecordingOutboxStore(new[] { operation });
        var dispatcher = new RecordingOutboxDispatcher();
        var outboxDispatcher = new SqlMiniBusOutboxDispatcher(
            store,
            dispatcher,
            new MiniBusSqlPersistenceOptions { DispatcherBatchSize = 10 },
            new SqlMiniBusOutboxMetrics());

        var dispatched = await outboxDispatcher.DispatchPendingAsync();

        Assert.Equal(1, dispatched);
        Assert.Contains(operation.Id, store.DispatchStatusAttempts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DispatchPendingAsync_InvalidConcurrencyDoesNotClaim(int limit)
    {
        var store = new RecordingOutboxStore([]);
        var dispatcher = new SqlMiniBusOutboxDispatcher(store, new RecordingOutboxDispatcher(),
            new MiniBusSqlPersistenceOptions { DispatcherMaxConcurrency = limit });

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => dispatcher.DispatchPendingAsync());
        Assert.Null(store.BatchSize);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DispatchPendingAsync_CancellationStopsAtLimitAndJoinsWorkers(int limit)
    {
        using var cancellation = new CancellationTokenSource();
        var store = new RecordingOutboxStore(Enumerable.Range(0, 6)
            .Select(_ => CreateOperation(MiniBusOutboxOperationKind.Send)).ToArray());
        var options = new MiniBusSqlPersistenceOptions();
        if (limit > 1)
        {
            options.DispatcherMaxConcurrency = limit;
        }

        var started = 0;
        var finished = 0;
        var transport = new CallbackDispatcher(async (_, token) =>
        {
            if (Interlocked.Increment(ref started) == limit)
            {
                cancellation.Cancel();
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
            finally
            {
                Interlocked.Increment(ref finished);
            }
        });
        var dispatcher = new SqlMiniBusOutboxDispatcher(store, transport, options);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.DispatchPendingAsync(cancellation.Token));
        Assert.Equal(limit, started);
        Assert.Equal(limit, finished);
        Assert.Empty(store.StatusAttempts);
    }

    [Fact]
    public async Task DispatchPendingBatchesAsync_MixedConcurrentResultsStopFurtherClaims()
    {
        var sent = CreateOperation(MiniBusOutboxOperationKind.Send);
        var stale = CreateOperation(MiniBusOutboxOperationKind.Send) with { AttemptCount = 3 };
        var failed = CreateOperation(MiniBusOutboxOperationKind.Publish);
        var store = new RecordingOutboxStore([sent, stale, failed]) { LostClaim = stale.Id };
        var dispatcher = new SqlMiniBusOutboxDispatcher(store,
            new RecordingOutboxDispatcher { FailingOperationId = failed.Id },
            new MiniBusSqlPersistenceOptions { DispatcherMaxConcurrency = 2 });

        Assert.Equal(1, await dispatcher.DispatchPendingBatchesAsync(3));
        Assert.Equal(1, store.Claims);
        Assert.Equal(failed.Id, Assert.Single(store.Failed));
        Assert.Contains(stale.Id, store.DispatchStatusAttempts);
        Assert.Contains(sent.Id, store.DispatchStatusAttempts);
        Assert.Equal(new[] { 1, 1, 3 }, store.StatusAttempts.Order());
    }

    [Fact]
    public async Task DispatchPendingAsync_StatusWritesOccupySlotsUntilCompletion()
    {
        var rows = Enumerable.Range(0, 3).Select(_ => CreateOperation(MiniBusOutboxOperationKind.Send)).ToArray();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        var store = new RecordingOutboxStore(rows)
        {
            BeforeDispatchStatus = () =>
            {
                if (Interlocked.Increment(ref writes) == 2)
                {
                    blocked.SetResult();
                }
                return release.Task;
            }
        };
        var transport = new CallbackDispatcher((row, _) =>
        {
            if (row.Id == rows[2].Id)
            {
                third.SetResult();
            }
            return Task.CompletedTask;
        });
        var dispatcher = new SqlMiniBusOutboxDispatcher(store, transport,
            new MiniBusSqlPersistenceOptions { DispatcherMaxConcurrency = 2 });

        var drain = dispatcher.DispatchPendingAsync();
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => third.Task.WaitAsync(TimeSpan.FromMilliseconds(100)));
            Assert.Empty(store.DispatchStatusAttempts);
        }
        finally
        {
            release.SetResult();
        }
        Assert.Equal(3, await drain);
        Assert.True(third.Task.IsCompletedSuccessfully);
        Assert.Equal(3, store.DispatchStatusAttempts.Count);
    }

    [Fact]
    public async Task DispatchPendingAsync_StatusErrorStillWaitsForSiblingSuccess()
    {
        var good = CreateOperation(MiniBusOutboxOperationKind.Send);
        var bad = CreateOperation(MiniBusOutboxOperationKind.Publish);
        var queued = CreateOperation(MiniBusOutboxOperationKind.Send);
        var unexpectedSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new RecordingOutboxStore([good, bad, queued]) { FailRecording = true };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new CallbackDispatcher(async (row, token) =>
        {
            if (row.Id == queued.Id)
            {
                unexpectedSend.SetResult();
                return;
            }
            if (row.Id == good.Id)
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
                return;
            }

            await started.Task;
            throw new InvalidOperationException("broker");
        });
        var dispatcher = new SqlMiniBusOutboxDispatcher(store, transport,
            new MiniBusSqlPersistenceOptions { DispatcherMaxConcurrency = 2 });

        var drain = dispatcher.DispatchPendingAsync();
        await store.RecordingFailed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => unexpectedSend.Task.WaitAsync(TimeSpan.FromMilliseconds(100)));
            Assert.False(drain.IsCompleted);
        }
        finally
        {
            release.SetResult();
        }
        await Assert.ThrowsAsync<IOException>(() => drain);
        Assert.False(unexpectedSend.Task.IsCompleted);
        Assert.Equal(good.Id, Assert.Single(store.DispatchStatusAttempts));
        Assert.Equal(bad.Id, Assert.Single(store.Failed));
    }

    private sealed class CallbackDispatcher(Func<MiniBusOutboxStoredOperation, CancellationToken, Task> send)
        : IMiniBusOutboxDispatcher
    {
        public Task DispatchAsync(MiniBusOutboxStoredOperation operation, CancellationToken cancellationToken = default)
            => send(operation, cancellationToken);
    }

    private static MiniBusOutboxStoredOperation CreateOperation(MiniBusOutboxOperationKind kind)
    {
        return new MiniBusOutboxStoredOperation(
            Guid.NewGuid(),
            $"outgoing-{Guid.NewGuid():N}",
            kind,
            BinaryData.FromString("{}"),
            typeof(TestCommand),
            new Dictionary<string, string>(StringComparer.Ordinal),
            DueTime: null,
            AttemptCount: 1);
    }

    private sealed record TestCommand(Guid Id) : ICommand;

    private sealed class RecordingOutboxStore : ISqlMiniBusOutboxStore, ISqlMiniBusOutboxBatchStore
    {
        private readonly IReadOnlyList<MiniBusOutboxStoredOperation> _operations;

        public RecordingOutboxStore(IReadOnlyList<MiniBusOutboxStoredOperation> operations)
        {
            _operations = operations;
        }

        public int ClaimFailureCount { get; init; }

        public bool RejectStatus { get; init; }

        public Guid? LostClaim { get; init; }

        public int Claims { get; private set; }

        public Func<Task>? BeforeDispatchStatus { get; init; }

        public bool FailRecording { get; init; }

        public TaskCompletionSource RecordingFailed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentBag<int> StatusAttempts { get; } = new();

        async Task<SqlMiniBusOutboxClaimResult> ISqlMiniBusOutboxBatchStore.ClaimBatchAsync(
            int batchSize,
            CancellationToken cancellationToken)
        {
            var operations = await ClaimPendingAsync(batchSize, cancellationToken);
            return new SqlMiniBusOutboxClaimResult(
                operations,
                ClaimFailureCount,
                ClaimFailureCount > 0 ? new InvalidOperationException("unknown identity") : null);
        }

        public int? BatchSize { get; private set; }

        public ConcurrentBag<Guid> DispatchStatusAttempts { get; } = new();

        public ConcurrentBag<Guid> Failed { get; } = new();

        public Task<IReadOnlyList<MiniBusOutboxStoredOperation>> ClaimPendingAsync(
            int batchSize,
            CancellationToken cancellationToken = default)
        {
            Claims++;
            BatchSize = batchSize;
            return Task.FromResult<IReadOnlyList<MiniBusOutboxStoredOperation>>(
                _operations
                    .Where(operation => !DispatchStatusAttempts.Contains(operation.Id))
                    .ToArray());
        }

        public async Task<bool> TryMarkDispatchedAsync(
            Guid operationId,
            int attemptCount,
            CancellationToken cancellationToken = default)
        {
            StatusAttempts.Add(attemptCount);
            if (BeforeDispatchStatus is not null)
            {
                await BeforeDispatchStatus();
            }

            DispatchStatusAttempts.Add(operationId);
            return !RejectStatus && LostClaim != operationId;
        }

        public Task<bool> TryMarkFailedAsync(
            Guid operationId,
            int attemptCount,
            Exception exception,
            CancellationToken cancellationToken = default)
        {
            StatusAttempts.Add(attemptCount);
            Failed.Add(operationId);
            if (FailRecording)
            {
                RecordingFailed.SetResult();
                throw new IOException("status");
            }
            return Task.FromResult(!RejectStatus && LostClaim != operationId);
        }

        public Task<int> CleanupAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class RecordingOutboxDispatcher : IMiniBusOutboxDispatcher
    {
        public Guid? FailingOperationId { get; init; }

        public Task DispatchAsync(
            MiniBusOutboxStoredOperation operation,
            CancellationToken cancellationToken = default)
        {
            if (operation.Id == FailingOperationId)
            {
                return Task.FromException(new InvalidOperationException("dispatch failed"));
            }

            return Task.CompletedTask;
        }
    }

    private sealed class RecordingMeterListener : IDisposable
    {
        private readonly HashSet<string> _meterNames;
        private readonly MeterListener _listener = new();

        public RecordingMeterListener(params string[] meterNames)
        {
            _meterNames = new HashSet<string>(meterNames, StringComparer.Ordinal);
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (_meterNames.Contains(instrument.Meter.Name))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
                Measurements.Add(RecordedMeasurement.Create(instrument, measurement, tags)));
            _listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
                Measurements.Add(RecordedMeasurement.Create(instrument, measurement, tags)));
            _listener.Start();
        }

        public List<RecordedMeasurement> Measurements { get; } = new();

        public void Dispose()
        {
            _listener.Dispose();
        }
    }

    private sealed record RecordedMeasurement(
        string MeterName,
        string InstrumentName,
        string? Unit,
        object Value,
        IReadOnlyDictionary<string, object?> Tags)
    {
        public static RecordedMeasurement Create<T>(
            Instrument instrument,
            T value,
            ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            return new RecordedMeasurement(
                instrument.Meter.Name,
                instrument.Name,
                instrument.Unit,
                value!,
                tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value, StringComparer.Ordinal));
        }
    }
}

[CollectionDefinition(nameof(SqlOutboxMetricsCollection), DisableParallelization = true)]
public sealed class SqlOutboxMetricsCollection
{
}
