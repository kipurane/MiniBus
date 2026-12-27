using Microsoft.Data.SqlClient;
using MiniBus.Tooling.Core;

namespace MiniBus.Tooling.Sql;

public static class SqlDeploymentInspector
{
    // Match key order and uniqueness independently of customer index names.
    private static readonly string[] RequiredKeys =
    [
        "Inbox:PK:EndpointKey,MessageKey",
        "Outbox:PK:Id",
        "Outbox:UX:OutgoingMessageId",
        "Outbox:IX:DispatchedUtc,ClaimedUtc,CreatedUtc",
        "Outbox:IX:EndpointName,IncomingMessageId",
        "Outbox:IX:CorrelationId,CreatedUtc",
        "Sagas:PK:Id",
        "Sagas:UX:DataTypeKey,CorrelationKey",
        "Sagas:IX:IsCompleted,CompletedUtc"
    ];

    private static readonly Dictionary<string, string> RequiredColumns = new()
    {
        ["Inbox"] = "EndpointKey MessageKey EndpointName MessageId ProcessedUtc HeadersJson CorrelationId",
        ["Outbox"] = "Id OutgoingMessageId EndpointName IncomingMessageId OperationKind MessageType Body HeadersJson " +
            "CorrelationId DueTime CreatedUtc ClaimedUtc DispatchedUtc AttemptCount LastError NextAttemptUtc QuarantinedUtc",
        ["Sagas"] = "DataTypeKey CorrelationKey Id DataType CorrelationId Data IsCompleted CreatedUtc UpdatedUtc CompletedUtc Version"
    };

    public static async Task<IReadOnlyList<DeploymentCheck>> ReadAsync(string connectionString, string schema,
        IReadOnlyCollection<string>? endpoints, CancellationToken token = default)
    {
        var results = new List<DeploymentCheck>();
        var stage = "sql.metadata";
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(token).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.Parameters.AddWithValue("@schema", schema);
            command.CommandText = """
                SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'),
                       HAS_PERMS_BY_NAME(QUOTENAME(@schema), 'SCHEMA', 'VIEW DEFINITION');
                SELECT t.name + '.' + c.name,
                       HAS_PERMS_BY_NAME(QUOTENAME(@schema) + '.' + QUOTENAME(t.name), 'OBJECT', 'SELECT')
                FROM sys.tables t JOIN sys.columns c ON t.object_id = c.object_id
                WHERE t.schema_id = SCHEMA_ID(@schema) AND t.name IN ('Inbox','Outbox','Sagas');
                SELECT t.name + ':' + CASE WHEN i.is_primary_key = 1 THEN 'PK'
                       WHEN i.is_unique = 1 THEN 'UX' ELSE 'IX' END + ':' +
                       STRING_AGG(c.name, ',') WITHIN GROUP (ORDER BY k.key_ordinal)
                FROM sys.tables t JOIN sys.indexes i ON t.object_id = i.object_id
                JOIN sys.index_columns k ON i.object_id = k.object_id AND i.index_id = k.index_id
                JOIN sys.columns c ON k.object_id = c.object_id AND k.column_id = c.column_id
                WHERE t.schema_id = SCHEMA_ID(@schema) AND t.name IN ('Inbox','Outbox','Sagas')
                  AND i.is_disabled = 0 AND i.is_hypothetical = 0 AND i.has_filter = 0 AND k.key_ordinal > 0
                GROUP BY t.name, i.index_id, i.is_primary_key, i.is_unique;
                """;
            var columns = new HashSet<string>();
            var keys = new HashSet<string>();
            var canRead = true;
            await using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                await reader.ReadAsync(token).ConfigureAwait(false);
                if (!Equals(reader[0], 1) && !Equals(reader[1], 1))
                    return [DeploymentCheck.Blocked(stage)];

                await reader.NextResultAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    columns.Add(reader.GetString(0));
                    canRead &= Equals(reader[1], 1);
                }

                await reader.NextResultAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                    keys.Add(reader.GetString(0));
            }

            var missing = RequiredColumns.SelectMany(pair => pair.Value.Split(' ').Select(c => $"{pair.Key}.{c}"))
                .Except(columns).ToArray();
            var absentKeys = RequiredKeys.Except(keys).ToArray();
            results.Add(DeploymentCheck.Evaluate("sql.columns", missing.Length == 0, string.Join(", ", missing)));
            results.Add(DeploymentCheck.Evaluate("sql.indexes", absentKeys.Length == 0, string.Join(", ", absentKeys)));
            results.Add(!canRead ? DeploymentCheck.Blocked("sql.select")
                : DeploymentCheck.Evaluate("sql.select", columns.Count > 0, "No tables found."));

            stage = "sql.orphans";
            if (endpoints is null || !columns.Contains("Outbox.EndpointName") || !columns.Contains("Outbox.DispatchedUtc"))
            {
                results.Add(DeploymentCheck.Unavailable(stage, "Requires deployment endpoints and outbox columns."));
                return results;
            }

            var tables = new SqlToolingTableNames(new MiniBusSqlToolingOptions { SchemaName = schema });
            command.CommandText = $"""
                SELECT DISTINCT EndpointName COLLATE Latin1_General_100_BIN2, DATALENGTH(EndpointName)
                FROM {tables.Outbox} WHERE DispatchedUtc IS NULL
                """;
            await using var pending = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
            var unknown = 0;
            while (await pending.ReadAsync(token).ConfigureAwait(false))
                if (!endpoints.Contains(pending.GetString(0), StringComparer.Ordinal)) unknown++;

            results.Add(DeploymentCheck.Evaluate(stage, unknown == 0, $"{unknown} undeclared endpoints have pending work."));
        }
        catch (SqlException error) when (!token.IsCancellationRequested)
        {
            results.Add(error.Number is 229 or 230 or 262 or 297 or 916 or 4060 or 18456
                ? DeploymentCheck.Blocked(stage)
                : new(stage, "fail", "SQL inspection failed."));
        }

        return results;
    }
}
