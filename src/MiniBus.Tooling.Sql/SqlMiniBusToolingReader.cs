using System.Data;
using System.Data.Common;
using System.Collections.ObjectModel;
using System.Text.Json;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Sql;

public sealed class SqlMiniBusToolingReader :
    IMiniBusInboxToolingReader,
    IMiniBusOutboxToolingReader,
    IMiniBusSagaToolingReader,
    IMiniBusTimelineToolingReader
{
    private const string CorrelationIdHeaderName = "MiniBus.CorrelationId";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlyDictionary<string, string> EmptyHeaders =
        new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly MiniBusSqlToolingOptions _options;
    private readonly SqlToolingTableNames _tableNames;
    private readonly bool _isUiAvailable;

    public SqlMiniBusToolingReader(MiniBusSqlToolingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.DefaultQueryLimit is <= 0 or > MiniBusToolingQueryFilter.MaximumLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.DefaultQueryLimit),
                options.DefaultQueryLimit,
                "The default SQL tooling query limit must be within the supported query range.");
        }

        if (options.OutboxClaimLeaseSeconds is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options.OutboxClaimLeaseSeconds));
        }

        _options = options;
        _tableNames = new SqlToolingTableNames(options);
        _isUiAvailable = options.IsUiAvailable;
    }

    public Task<SqlHealth> ReadHealthAsync(CancellationToken cancellationToken = default) =>
        ReadHealthAsync(null, cancellationToken);

    public async Task<SqlHealth> ReadHealthAsync(DateTimeOffset? since, CancellationToken cancellationToken)
    {
        await using var connection = _options.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var observed = DateTimeOffset.UtcNow;
        AddParameter(command, "@Cutoff", observed.AddHours(-24));
        var seconds = (observed - since)?.TotalSeconds;
        if (seconds is not (>= 1 and <= 300)) seconds = null;
        AddParameter(command, "@Since", seconds.HasValue ? since : observed);
        AddParameter(command, "@Now", observed);
        AddParameter(command, "@Lease", _options.OutboxClaimLeaseSeconds);
        command.CommandText = $"""
            WITH work AS (
                SELECT EndpointName, OutgoingMessageId, DispatchedUtc, QuarantinedUtc, ClaimedUtc, NextAttemptUtc,
                       CASE WHEN DispatchedUtc IS NULL AND QuarantinedUtc IS NULL THEN 1 ELSE 0 END AS active,
                       DATEADD(second, CAST(@Lease AS int), ClaimedUtc) AS leaseEnd,
                       COALESCE(NextAttemptUtc, CreatedUtc) AS ready
                FROM {_tableNames.Outbox}
            )
            SELECT EndpointName COLLATE Latin1_General_100_BIN2 AS Endpoint,
                   COUNT_BIG(CASE WHEN active = 1 THEN 1 END),
                   MAX(DispatchedUtc),
                   COUNT_BIG(CASE WHEN active = 1 AND NextAttemptUtc IS NOT NULL THEN 1 END),
                   MIN(CASE WHEN active = 1 AND NextAttemptUtc IS NOT NULL THEN OutgoingMessageId END),
                   COUNT_BIG(CASE WHEN QuarantinedUtc IS NOT NULL AND DispatchedUtc IS NULL THEN 1 END),
                   MIN(CASE WHEN QuarantinedUtc IS NOT NULL AND DispatchedUtc IS NULL THEN OutgoingMessageId END),
                   MIN(CASE WHEN active = 1 THEN OutgoingMessageId END),
                   COUNT_BIG(CASE WHEN active = 1 AND leaseEnd < @Now THEN 1 END),
                   MIN(CASE WHEN active = 1 AND leaseEnd < @Now THEN OutgoingMessageId END),
                   MIN(CASE WHEN active = 1 AND ready <= @Now
                       AND (ClaimedUtc IS NULL OR leaseEnd < @Now)
                       THEN CASE WHEN leaseEnd > ready THEN leaseEnd ELSE ready END END),
                   COUNT_BIG(CASE WHEN active = 1 AND ClaimedUtc IS NOT NULL AND leaseEnd IS NULL THEN 1 END),
                   COUNT_BIG(CASE WHEN DispatchedUtc > @Since AND DispatchedUtc <= @Now THEN 1 END)
            FROM work
            GROUP BY EndpointName COLLATE Latin1_General_100_BIN2, DATALENGTH(EndpointName)
            ORDER BY Endpoint, DATALENGTH(EndpointName);

            SELECT COUNT_BIG(*), MIN(CorrelationId)
            FROM {_tableNames.Saga}
            WHERE IsCompleted = 0 AND UpdatedUtc <= @Cutoff;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var endpoints = new List<DispatchHealth>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var unknownLease = reader.GetInt64(11) > 0;
            endpoints.Add(new(reader.GetString(0), reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt64(5), reader.IsDBNull(6) ? null : reader.GetString(6))
            {
                BacklogMessageId = reader.IsDBNull(7) ? null : reader.GetString(7),
                ExpiredClaims = unknownLease ? null : reader.GetInt64(8),
                ExpiredMessageId = reader.IsDBNull(9) ? null : reader.GetString(9),
                OldestEligibleSeconds = unknownLease || reader.IsDBNull(10)
                    ? null : (observed - reader.GetFieldValue<DateTimeOffset>(10)).TotalSeconds,
                IntervalDispatches = seconds.HasValue ? reader.GetInt64(12) : null
            });
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new(observed, endpoints, reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1))
        {
            IntervalSeconds = seconds
        };
    }

    public async Task<MiniBusToolingQueryResult<MiniBusInboxRecord>> ListAsync(
        MiniBusToolingQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        EnsureValidFilter(filter);

        var unsupportedReason = ValidateInboxSupport(filter);
        if (unsupportedReason is not null)
        {
            return MiniBusToolingQueryResult<MiniBusInboxRecord>.Unsupported(
                unsupportedReason);
        }

        await using var connection = _options.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteInboxAsync(connection, filter, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MiniBusToolingQueryResult<MiniBusInboxRecord>> ExecuteInboxAsync(
        DbConnection connection,
        MiniBusToolingQueryFilter filter,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var limit = filter.Limit ?? _options.DefaultQueryLimit;
        AddParameter(command, "@Limit", limit + 1);
        var predicates = new List<string>();
        if (!AddCursor(command, predicates, filter.Cursor, "ProcessedUtc"))
        {
            return MiniBusToolingQueryResult<MiniBusInboxRecord>.Unsupported("Invalid list cursor.");
        }

        AddEndpoint(command, predicates, filter.EndpointName);

        if (!string.IsNullOrWhiteSpace(filter.MessageId))
        {
            predicates.Add(ExactId("MessageId", "@MessageId"));
            AddParameter(command, "@MessageId", filter.MessageId);
        }

        if (!string.IsNullOrWhiteSpace(filter.CorrelationId))
        {
            const string header = """
                JSON_VALUE(CASE WHEN ISJSON(HeadersJson) = 1 THEN HeadersJson END, '$."MiniBus.CorrelationId"')
                """;
            predicates.Add($"""
                ({ExactId("CorrelationId", "@CorrelationId")}
                 OR (NULLIF(LTRIM(RTRIM(CorrelationId)), N'') IS NULL
                     AND {ExactId(header, "@CorrelationId")}))
                """);
            AddParameter(command, "@CorrelationId", filter.CorrelationId);
        }

        if (filter.FromUtc is not null)
        {
            predicates.Add("ProcessedUtc >= @FromUtc");
            AddParameter(command, "@FromUtc", filter.FromUtc);
        }

        if (filter.ToUtc is not null)
        {
            predicates.Add("ProcessedUtc <= @ToUtc");
            AddParameter(command, "@ToUtc", filter.ToUtc);
        }

        var whereClause = CreateWhereClause(predicates);
        command.CommandText = $"""
            SELECT TOP (@Limit)
                EndpointName,
                MessageId,
                ProcessedUtc,
                HeadersJson,
                CorrelationId
            FROM {_tableNames.Inbox}
            {whereClause}
            ORDER BY ProcessedUtc DESC, EndpointKey DESC, MessageKey DESC;
            """;

        var records = new List<MiniBusInboxRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var headers = DeserializeHeaders(GetStringOrEmpty(reader, 3));
            records.Add(new MiniBusInboxRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                GetCorrelationId(reader, 4, headers),
                headers));
        }

        return Page(records, limit, row => new Cursor("ProcessedUtc", row.ProcessedUtc, null, row.EndpointName, row.MessageId));
    }

    async Task<MiniBusToolingQueryResult<MiniBusOutboxRecord>> IMiniBusOutboxToolingReader.ListAsync(
        MiniBusToolingQueryFilter filter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);

        EnsureValidFilter(filter);

        var unsupportedReason = TryGetOutboxStatus(filter, out var status);
        if (unsupportedReason is not null)
        {
            return MiniBusToolingQueryResult<MiniBusOutboxRecord>.Unsupported(
                unsupportedReason);
        }

        await using var connection = _options.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteOutboxAsync(connection, filter, status, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MiniBusToolingQueryResult<MiniBusOutboxRecord>> ExecuteOutboxAsync(
        DbConnection connection,
        MiniBusToolingQueryFilter filter,
        MiniBusOutboxStatus? status,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var limit = filter.Limit ?? _options.DefaultQueryLimit;
        AddParameter(command, "@Limit", limit + 1);
        var predicates = new List<string>();
        if (!AddCursor(command, predicates, filter.Cursor, "CreatedUtc"))
        {
            return MiniBusToolingQueryResult<MiniBusOutboxRecord>.Unsupported("Invalid list cursor.");
        }
        if (filter.OutboxOperationId is { } operationId)
        {
            predicates.Add("Id = @OperationId");
            AddParameter(command, "@OperationId", operationId);
        }

        if (!string.IsNullOrWhiteSpace(filter.MessageType))
        {
            predicates.Add("MessageType = @MessageType");
            AddParameter(command, "@MessageType", filter.MessageType);
        }

        AddEndpoint(command, predicates, filter.EndpointName);

        if (!string.IsNullOrWhiteSpace(filter.MessageId))
        {
            predicates.Add($"""
                ({ExactId("IncomingMessageId", "@MessageId")} OR {ExactId("OutgoingMessageId", "@MessageId")})
                """);
            AddParameter(command, "@MessageId", filter.MessageId);
        }

        if (!string.IsNullOrWhiteSpace(filter.CorrelationId))
        {
            predicates.Add(ExactId("CorrelationId", "@CorrelationId"));
            AddParameter(command, "@CorrelationId", filter.CorrelationId);
        }

        AddParameter(command, "@LeaseSeconds", _options.OutboxClaimLeaseSeconds);
        if (status is not null)
        {
            predicates.Add("RecoveryStatus = @Status");
            AddParameter(command, "@Status", (int)status.Value);
        }

        if (filter.FromUtc is not null)
        {
            predicates.Add("CreatedUtc >= @FromUtc");
            AddParameter(command, "@FromUtc", filter.FromUtc);
        }

        if (filter.ToUtc is not null)
        {
            predicates.Add("CreatedUtc <= @ToUtc");
            AddParameter(command, "@ToUtc", filter.ToUtc);
        }

        var whereClause = CreateWhereClause(predicates);
        command.CommandText = $"""
            DECLARE @Now datetimeoffset = SYSUTCDATETIME();
            SELECT TOP (@Limit)
                Id,
                OutgoingMessageId,
                EndpointName,
                IncomingMessageId,
                OperationKind,
                MessageType,
                DueTime,
                CreatedUtc,
                ClaimedUtc,
                DispatchedUtc,
                AttemptCount,
                LastError,
                HeadersJson,
                CorrelationId,
                NextAttemptUtc,
                QuarantinedUtc,
                @Now,
                RecoveryStatus
            FROM {_tableNames.Outbox}
            CROSS APPLY (VALUES (CASE
                WHEN DispatchedUtc IS NOT NULL THEN {(int)MiniBusOutboxStatus.Dispatched}
                WHEN QuarantinedUtc IS NOT NULL THEN {(int)MiniBusOutboxStatus.Quarantined}
                WHEN ClaimedUtc < DATEADD(second, -CAST(@LeaseSeconds AS int), @Now) THEN {(int)MiniBusOutboxStatus.ExpiredClaim}
                WHEN ClaimedUtc IS NOT NULL THEN {(int)MiniBusOutboxStatus.Claimed}
                WHEN NextAttemptUtc > @Now THEN {(int)MiniBusOutboxStatus.RetryScheduled}
                WHEN NextAttemptUtc IS NOT NULL THEN {(int)MiniBusOutboxStatus.RetryDue}
                WHEN NULLIF(LTRIM(RTRIM(LastError)), N'') IS NOT NULL THEN {(int)MiniBusOutboxStatus.Failed}
                ELSE {(int)MiniBusOutboxStatus.Pending}
            END)) AS recovery(RecoveryStatus)
            {whereClause}
            ORDER BY CreatedUtc DESC, Id DESC;
            """;

        var records = new List<MiniBusOutboxRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var headers = DeserializeHeaders(GetStringOrEmpty(reader, 12));
            var lastError = GetNonWhiteSpaceString(reader, 11);
            DateTimeOffset? claimedUtc = reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8);
            var recoveryStatus = (MiniBusOutboxStatus)reader.GetInt32(17);
            var record = new MiniBusOutboxRecord(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
                reader.GetFieldValue<DateTimeOffset>(7),
                claimedUtc,
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                reader.GetInt32(10),
                SqlToolingTextRedactor.Summarize(lastError),
                recoveryStatus,
                headers)
            {
                CorrelationId = GetCorrelationId(reader, 13, headers),
                NextAttemptUtc = reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
                QuarantinedUtc = reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
                ClaimAge = reader.GetFieldValue<DateTimeOffset>(16) - claimedUtc,
                ClaimExpired = claimedUtc is null || _options.OutboxClaimLeaseSeconds is null
                    ? null
                    : recoveryStatus == MiniBusOutboxStatus.ExpiredClaim
            };

            records.Add(record);
        }

        return Page(records, limit, row => new Cursor("CreatedUtc", row.CreatedUtc, row.Id));
    }

    async Task<MiniBusToolingQueryResult<MiniBusSagaRecord>> IMiniBusSagaToolingReader.ListAsync(
        MiniBusToolingQueryFilter filter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);

        EnsureValidFilter(filter);

        var unsupportedReason = TryGetSagaStatus(filter, out var status);
        if (unsupportedReason is not null)
        {
            return MiniBusToolingQueryResult<MiniBusSagaRecord>.Unsupported(
                unsupportedReason);
        }

        await using var connection = _options.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteSagaAsync(connection, filter, status, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MiniBusToolingQueryResult<MiniBusSagaRecord>> ExecuteSagaAsync(
        DbConnection connection,
        MiniBusToolingQueryFilter filter,
        MiniBusSagaStatus? status,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var limit = filter.Limit ?? _options.DefaultQueryLimit;
        AddParameter(command, "@Limit", limit + 1);
        var predicates = new List<string>();
        if (!AddCursor(command, predicates, filter.Cursor, "UpdatedUtc"))
        {
            return MiniBusToolingQueryResult<MiniBusSagaRecord>.Unsupported("Invalid list cursor.");
        }

        if (!string.IsNullOrWhiteSpace(filter.CorrelationId))
        {
            predicates.Add(ExactId("CorrelationId", "@CorrelationId"));
            AddParameter(command, "@CorrelationId", filter.CorrelationId);
        }

        if (status is not null)
        {
            predicates.Add(status.Value switch
            {
                MiniBusSagaStatus.Completed => "IsCompleted = 1",
                MiniBusSagaStatus.Active => "IsCompleted = 0",
                _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported saga status.")
            });
        }

        if (filter.FromUtc is not null)
        {
            predicates.Add("UpdatedUtc >= @FromUtc");
            AddParameter(command, "@FromUtc", filter.FromUtc);
        }

        if (filter.ToUtc is not null)
        {
            predicates.Add("UpdatedUtc <= @ToUtc");
            AddParameter(command, "@ToUtc", filter.ToUtc);
        }

        var whereClause = CreateWhereClause(predicates);
        command.CommandText = $"""
            SELECT TOP (@Limit)
                Id,
                DataType,
                CorrelationId,
                CreatedUtc,
                UpdatedUtc,
                IsCompleted,
                CompletedUtc,
                Version
            FROM {_tableNames.Saga}
            {whereClause}
            ORDER BY UpdatedUtc DESC, Id DESC;
            """;

        var records = new List<MiniBusSagaRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var isCompleted = reader.GetBoolean(5);
            var recordStatus = isCompleted ? MiniBusSagaStatus.Completed : MiniBusSagaStatus.Active;
            var record = new MiniBusSagaRecord(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetFieldValue<DateTimeOffset>(4),
                isCompleted,
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
                Convert.ToBase64String(reader.GetFieldValue<byte[]>(7)),
                recordStatus);

            records.Add(record);
        }

        return Page(records, limit, row => new Cursor("UpdatedUtc", row.UpdatedUtc, row.Id));
    }

    public async Task<MiniBusMessageTimeline> ReadAsync(
        MiniBusTimelineQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var validation = query.Validate();
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.Error, nameof(query));
        }

        var filter = new MiniBusToolingQueryFilter
        {
            MessageId = query.MessageId,
            CorrelationId = query.CorrelationId,
            FromUtc = query.FromUtc,
            ToUtc = query.ToUtc,
            Limit = query.Limit
        };

        await using var connection = _options.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var inbox = await ExecuteInboxAsync(connection, filter, cancellationToken).ConfigureAwait(false);
        var outbox = await ExecuteOutboxAsync(connection, filter, status: null, cancellationToken).ConfigureAwait(false);

        var correlationId = query.CorrelationId
                            ?? inbox.Records.Select(record => record.CorrelationId).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
                            ?? outbox.Records
                                .Select(record => record.CorrelationId)
                                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        var sagaFilter = new MiniBusToolingQueryFilter
        {
            CorrelationId = correlationId,
            FromUtc = query.FromUtc,
            ToUtc = query.ToUtc,
            Limit = query.Limit
        };
        var sagas = string.IsNullOrWhiteSpace(correlationId)
            ? MiniBusToolingQueryResult<MiniBusSagaRecord>.Success(Array.Empty<MiniBusSagaRecord>())
            : await ExecuteSagaAsync(connection, sagaFilter, status: null, cancellationToken).ConfigureAwait(false);

        var fragments = inbox.Records.Select(ToFragment)
            .Concat(outbox.Records.Select(ToFragment))
            .Concat(sagas.Records.Select(ToFragment))
            .OrderByDescending(fragment => fragment.Timestamp)
            .Take(query.Limit ?? _options.DefaultQueryLimit)
            .OrderBy(fragment => fragment.Timestamp)
            .ToArray();

        return new MiniBusMessageTimeline(
            query,
            fragments,
            CreateSourceAvailability(_isUiAvailable))
        {
            IsTruncated = inbox.IsTruncated || outbox.IsTruncated || sagas.IsTruncated
                || inbox.Records.Count + outbox.Records.Count + sagas.Records.Count > fragments.Length
        };
    }

    private static MiniBusTimelineFragment ToFragment(MiniBusInboxRecord record)
    {
        return new MiniBusTimelineFragment(
            MiniBusTimelineSource.Inbox,
            "processed",
            record.ProcessedUtc,
            $"Inbox processed {record.MessageId}",
            new Dictionary<string, string>
            {
                ["endpoint"] = record.EndpointName,
                ["messageId"] = record.MessageId,
                ["correlationId"] = record.CorrelationId ?? string.Empty
            });
    }

    private static MiniBusTimelineFragment ToFragment(MiniBusOutboxRecord record)
    {
        return new MiniBusTimelineFragment(
            MiniBusTimelineSource.Outbox,
            record.Status.ToString(),
            record.DispatchedUtc ?? record.QuarantinedUtc ?? record.ClaimedUtc ?? record.CreatedUtc,
            $"Outbox {record.OperationKind} {record.MessageType}",
            new Dictionary<string, string>
            {
                ["id"] = record.Id.ToString("D"),
                ["endpoint"] = record.EndpointName,
                ["incomingMessageId"] = record.IncomingMessageId,
                ["outgoingMessageId"] = record.OutgoingMessageId,
                ["attemptCount"] = record.AttemptCount.ToString(),
                ["nextAttemptUtc"] = record.NextAttemptUtc?.ToString("O") ?? string.Empty,
                ["quarantinedUtc"] = record.QuarantinedUtc?.ToString("O") ?? string.Empty,
                ["claimAge"] = record.ClaimAge?.ToString("c") ?? string.Empty,
                ["claimExpired"] = record.ClaimExpired?.ToString() ?? (record.ClaimedUtc is null ? "" : "Unknown"),
                ["lastErrorSummary"] = record.LastErrorSummary ?? string.Empty,
                ["correlationId"] = record.CorrelationId ?? string.Empty,
                ["status"] = record.Status.ToString()
            });
    }

    private static MiniBusTimelineFragment ToFragment(MiniBusSagaRecord record)
    {
        return new MiniBusTimelineFragment(
            MiniBusTimelineSource.Saga,
            record.Status.ToString(),
            record.CompletedUtc ?? record.UpdatedUtc,
            $"Saga {record.DataType}",
            new Dictionary<string, string>
            {
                ["id"] = record.Id.ToString("D"),
                ["correlationId"] = record.CorrelationId,
                ["status"] = record.Status.ToString(),
                ["version"] = record.Version
            });
    }

    private static IReadOnlyList<MiniBusTimelineSourceAvailability> CreateSourceAvailability(bool isUiAvailable)
    {
        return new[]
        {
            new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Inbox, true),
            new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Outbox, true),
            new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Saga, true),
            new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Broker, false, "Broker history is unavailable in SQL timelines."),
            new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Logs, false, "Structured log tooling provider is not configured."),
            new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Traces, false, "Trace tooling provider is not configured."),
            new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Audit, false, "Audit tooling provider is not configured."),
            new MiniBusTimelineSourceAvailability(MiniBusTimelineSource.Metrics, false, "Metrics tooling provider is not configured."),
            new MiniBusTimelineSourceAvailability(
                MiniBusTimelineSource.Ui,
                isUiAvailable,
                isUiAvailable ? null : "UI tooling provider is not configured.")
        };
    }

    // Keep an indexable equality. BIN2 distinguishes case and accents, but SQL still pads spaces.
    private static string ExactId(string expression, string parameter) => $"""
        ({expression} = {parameter}
         AND {expression} COLLATE Latin1_General_100_BIN2 = {parameter}
         AND DATALENGTH({expression}) = DATALENGTH({parameter}))
        """;

    private static void AddEndpoint(DbCommand command, List<string> predicates, string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return;

        predicates.Add(ExactId("EndpointName", "@EndpointName"));
        AddParameter(command, "@EndpointName", endpoint);
    }

    private sealed record Cursor(string Column, DateTimeOffset? Time, Guid? Id,
        string? Endpoint = null, string? Message = null);

    private static MiniBusToolingQueryResult<T> Page<T>(List<T> rows, int limit, Func<T, Cursor> position)
    {
        if (rows.Count <= limit) return MiniBusToolingQueryResult<T>.Success(rows);
        rows.RemoveAt(limit);
        return MiniBusToolingQueryResult<T>.Success(rows) with
        {
            NextCursor = System.Buffers.Text.Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(position(rows[^1])))
        };
    }

    private static bool AddCursor(DbCommand command, List<string> predicates, string? token, string column)
    {
        if (token is null) return true;
        if (token.Length is 0 or > 4096) return false;

        Cursor? cursor;
        try
        {
            cursor = JsonSerializer.Deserialize<Cursor>(System.Buffers.Text.Base64Url.DecodeFromChars(token));
        }
        catch (Exception error) when (error is JsonException or FormatException)
        {
            return false;
        }

        // Only the caller's hard-coded column name enters SQL. All position values are parameters.
        if (cursor is null || cursor.Column != column || cursor.Time is null) return false;
        AddParameter(command, "@Time", cursor.Time);
        if (column == "ProcessedUtc")
        {
            if (cursor.Endpoint is not { Length: <= 200 } || cursor.Message is not { Length: <= 200 }) return false;
            AddParameter(command, "@LastEndpoint", cursor.Endpoint);
            AddParameter(command, "@LastMessage", cursor.Message);
            predicates.Add("""
                (ProcessedUtc < @Time OR (ProcessedUtc = @Time AND
                    (EndpointKey < CONVERT(varbinary(400), @LastEndpoint)
                     OR (EndpointKey = CONVERT(varbinary(400), @LastEndpoint)
                         AND MessageKey < CONVERT(varbinary(400), @LastMessage)))))
                """);
        }
        else
        {
            if (cursor.Id is null) return false;
            AddParameter(command, "@LastId", cursor.Id.Value);
            predicates.Add($"({column} < @Time OR ({column} = @Time AND Id < @LastId))");
        }

        return true;
    }

    private static void EnsureValidFilter(MiniBusToolingQueryFilter filter)
    {
        var validation = filter.Validate();
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.Error, nameof(filter));
        }
    }

    private static string? ValidateInboxSupport(MiniBusToolingQueryFilter filter)
    {
        if (filter.OutboxOperationId.HasValue) return "Operation ID requires outbox records.";
        if (!string.IsNullOrWhiteSpace(filter.MessageType)) return "Message type requires outbox records.";
        return !string.IsNullOrWhiteSpace(filter.Status)
               && !StringEquals(filter.Status, "Processed")
            ? "Inbox records support only the 'Processed' status filter."
            : null;
    }

    private string? TryGetOutboxStatus(
        MiniBusToolingQueryFilter filter,
        out MiniBusOutboxStatus? status)
    {
        status = null;
        if (string.IsNullOrWhiteSpace(filter.Status))
        {
            return null;
        }

        if (TryParseNamedEnum(filter.Status, out MiniBusOutboxStatus parsedStatus))
        {
            if (parsedStatus == MiniBusOutboxStatus.ExpiredClaim && _options.OutboxClaimLeaseSeconds is null)
            {
                return "ExpiredClaim requires OutboxClaimLeaseSeconds. Claim expiry is unknown.";
            }

            status = parsedStatus;
            return null;
        }

        return $"Supported outbox statuses: {string.Join(", ", Enum.GetNames<MiniBusOutboxStatus>())}.";
    }

    private static string? TryGetSagaStatus(
        MiniBusToolingQueryFilter filter,
        out MiniBusSagaStatus? status)
    {
        status = null;
        if (filter.OutboxOperationId.HasValue) return "Operation ID requires outbox records.";
        if (!string.IsNullOrWhiteSpace(filter.MessageType)) return "Message type requires outbox records.";
        if (!string.IsNullOrWhiteSpace(filter.EndpointName)
            || !string.IsNullOrWhiteSpace(filter.MessageId))
        {
            return "Saga records do not expose endpoint or message id fields.";
        }

        if (string.IsNullOrWhiteSpace(filter.Status))
        {
            return null;
        }

        if (TryParseNamedEnum(filter.Status, out MiniBusSagaStatus parsedStatus))
        {
            status = parsedStatus;
            return null;
        }

        return "Saga records support Active and Completed status filters.";
    }

    private static string CreateWhereClause(IReadOnlyCollection<string> predicates)
    {
        return predicates.Count == 0
            ? string.Empty
            : $"WHERE {string.Join($"{Environment.NewLine}  AND ", predicates)}";
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static string GetStringOrEmpty(DbDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? string.Empty : reader.GetString(ordinal);
    }

    private static string? GetNonWhiteSpaceString(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var value = reader.GetString(ordinal);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static IReadOnlyDictionary<string, string> DeserializeHeaders(string headersJson)
    {
        if (string.IsNullOrWhiteSpace(headersJson))
        {
            return EmptyHeaders;
        }

        try
        {
            var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(headersJson, JsonOptions);
            return SanitizeHeaders(headers);
        }
        catch (JsonException)
        {
            return EmptyHeaders;
        }
    }

    private static IReadOnlyDictionary<string, string> SanitizeHeaders(
        IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null)
        {
            return EmptyHeaders;
        }

        if (!headers.TryGetValue(CorrelationIdHeaderName, out var correlationId)
            || string.IsNullOrWhiteSpace(correlationId))
        {
            return EmptyHeaders;
        }

        return new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CorrelationIdHeaderName] = correlationId
            });
    }

    private static string? GetHeader(
        IReadOnlyDictionary<string, string> headers,
        string name)
    {
        return headers.TryGetValue(name, out var value) ? value : null;
    }

    private static string? GetCorrelationId(
        DbDataReader reader,
        int ordinal,
        IReadOnlyDictionary<string, string> headers)
    {
        if (!reader.IsDBNull(ordinal))
        {
            var value = reader.GetString(ordinal);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return GetHeader(headers, CorrelationIdHeaderName);
    }

    private static class EnumNameCache<TEnum>
        where TEnum : struct, Enum
    {
        public static readonly HashSet<string> Names =
            new(Enum.GetNames<TEnum>(), StringComparer.OrdinalIgnoreCase);
    }

    private static bool TryParseNamedEnum<TEnum>(string value, out TEnum parsed)
        where TEnum : struct, Enum
    {
        var trimmedValue = value.Trim();
        if (!EnumNameCache<TEnum>.Names.Contains(trimmedValue))
        {
            parsed = default;
            return false;
        }

        return Enum.TryParse(trimmedValue, ignoreCase: true, out parsed);
    }

    private static bool StringEquals(string? left, string? right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
