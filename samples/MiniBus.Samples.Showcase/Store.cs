using Microsoft.Data.SqlClient;
using MiniBus.Core.Headers;
using MiniBus.Core.Identity;
using MiniBus.Core.Persistence;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;
using MiniBus.Samples.Contracts;
using MiniBus.Samples.Contracts.Billing;

internal sealed record Order(int Number, string Invoice, string MessageId, string Submission, bool Received, int Invoices,
    int Receipts, string? Command, string? Saga, long? Sequence, DateTimeOffset? Enqueued,
    string? Recovery, List<Attempt> Attempts, List<Operation> Outbox)
{
    public int Reservations => Attempts.Count(a => !a.Failed);
    public bool Billed => Received && Invoices == 1 && Receipts == 1;
    public bool Done => Billed && Reservations == 1 && (Sequence is null ||
        (Settled && Attempts.Any(a => !a.Failed && a.OriginalId == Command && a.MessageId == Recovery)));
    public bool AtHead { get; set; }
    public bool Settled { get; set; }
    public bool Sent { get; set; }
}

internal sealed record Attempt(DateTimeOffset At, string MessageId, bool Failed, string OriginalId);
internal sealed record Operation(string Type, string Id, DateTimeOffset? Dispatched);

internal sealed class Store(string sql)
{
    private readonly SqlMiniBusOutboxWriter _writer = CreateWriter();

    private static SqlMiniBusOutboxWriter CreateWriter()
    {
        var identities = new MiniBusMessageIdentityRegistry();
        SampleMessageIdentities.Configure(identities);
        return new(new MiniBusSqlPersistenceOptions(),
            new SqlOutboxOperationSerializer(new SystemTextJsonMessageSerializer(), messageIdentities: identities));
    }

    public async Task<bool> Place(int previousNumber, CancellationToken token)
    {
        await using var connection = new SqlConnection(sql);
        await connection.OpenAsync(token);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(token);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Serialize even a replay racing an earlier request whose commit result was lost.
        command.CommandText = "SELECT ISNULL(MAX(Number),0) FROM dbo.ShowcaseOrders WITH (UPDLOCK,HOLDLOCK)";
        if ((int)(await command.ExecuteScalarAsync(token))! != previousNumber)
            return false;

        var invoice = $"invoice-{Guid.NewGuid():N}";
        var operation = new MiniBusOutboxOperation(MiniBusOutboxOperationKind.Send,
            new CreateInvoice(invoice, "sample-customer", 123.45m), typeof(CreateInvoice),
            new Dictionary<string, string> { [MiniBusHeaderNames.CorrelationId] = invoice }, null);
        var message = await _writer.EnqueueAsync(transaction, "Showcase", operation, token);
        command.CommandText = "INSERT dbo.ShowcaseOrders (Invoice,MessageId) VALUES(@invoice,@message)";
        command.Parameters.AddWithValue("@invoice", invoice);
        command.Parameters.AddWithValue("@message", message);
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    public Task Initialize(CancellationToken token) => Execute("""
        IF OBJECT_ID('dbo.ShowcaseOrders') IS NULL
        BEGIN
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            CREATE TABLE dbo.ShowcaseSettings (Outage bit NOT NULL);
            INSERT dbo.ShowcaseSettings VALUES(0);
            CREATE TABLE dbo.ShowcaseOrders (
                Number int IDENTITY PRIMARY KEY, Invoice nvarchar(100) UNIQUE NOT NULL,
                MessageId nvarchar(200) UNIQUE NOT NULL, Delivery bigint, Enqueued datetimeoffset,
                Recovery nvarchar(100));
            CREATE TABLE dbo.ShowcaseAttempts (
                Id int IDENTITY PRIMARY KEY, Invoice nvarchar(100) REFERENCES dbo.ShowcaseOrders(Invoice),
                MessageId nvarchar(200), OriginalId nvarchar(200), Failed bit NOT NULL, At datetimeoffset DEFAULT SYSDATETIMEOFFSET());
            CREATE UNIQUE INDEX OneReservation ON dbo.ShowcaseAttempts(Invoice) WHERE Failed=0;
            COMMIT;
        END
        """, token);

    public async Task Execute(string statement, CancellationToken token, params (string Name, object Value)[] values)
    {
        await using var connection = new SqlConnection(sql);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = statement;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }
        await command.ExecuteNonQueryAsync(token);
    }

    public async Task<(bool Down, List<Order> Orders)> Read(CancellationToken token)
    {
        await using var connection = new SqlConnection(sql);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Outage FROM dbo.ShowcaseSettings;
            SELECT TOP (20) Number,Invoice,MessageId,Delivery,Enqueued,Recovery INTO #recent
                FROM dbo.ShowcaseOrders ORDER BY Number DESC;
            SELECT r.Number,r.Invoice,r.MessageId,i.ProcessedUtc,s.IsCompleted,r.Delivery,r.Enqueued,r.Recovery,
                CASE WHEN p.Id IS NULL THEN 'Unknown'
                     WHEN p.DispatchedUtc IS NOT NULL THEN 'Acknowledged'
                     WHEN p.QuarantinedUtc IS NOT NULL THEN 'Quarantined'
                     WHEN p.NextAttemptUtc IS NOT NULL THEN 'Retry pending'
                     ELSE 'Queued' END
                FROM #recent r
                LEFT JOIN MiniBus.Outbox p ON p.OutgoingMessageId=r.MessageId AND p.EndpointName='Showcase'
                LEFT JOIN MiniBus.Inbox i ON i.MessageId=r.MessageId AND i.EndpointName='Billing'
                LEFT JOIN MiniBus.Sagas s ON s.CorrelationId=r.Invoice ORDER BY r.Number DESC;
            SELECT r.Number,a.At,a.MessageId,a.Failed,a.OriginalId FROM #recent r
                JOIN dbo.ShowcaseAttempts a ON a.Invoice=r.Invoice ORDER BY a.Id;
            SELECT r.Number,o.MessageType,o.OutgoingMessageId,o.DispatchedUtc FROM #recent r
                JOIN MiniBus.Outbox o ON o.IncomingMessageId=r.MessageId AND o.EndpointName='Billing' ORDER BY o.CreatedUtc;
            """;
        await using var rows = await command.ExecuteReaderAsync(token);
        await rows.ReadAsync(token);
        var down = rows.GetBoolean(0);
        var orders = new List<Order>();
        await rows.NextResultAsync(token);
        while (await rows.ReadAsync(token))
        {
            orders.Add(new(rows.GetInt32(0), rows.GetString(1), rows.GetString(2), rows.GetString(8), !rows.IsDBNull(3),
                0, 0, null, rows.IsDBNull(4) ? null : rows.GetBoolean(4) ? "Completed" : "Awaiting payment",
                rows[5] as long?, rows[6] as DateTimeOffset?, rows[7] as string, [], []));
        }
        var index = orders.ToDictionary(o => o.Number);
        await rows.NextResultAsync(token);
        while (await rows.ReadAsync(token))
        {
            index[rows.GetInt32(0)].Attempts.Add(new(rows.GetDateTimeOffset(1), rows.GetString(2), rows.GetBoolean(3), rows.GetString(4)));
        }
        await rows.NextResultAsync(token);
        while (await rows.ReadAsync(token))
        {
            index[rows.GetInt32(0)].Outbox.Add(new(rows.GetString(1), rows.GetString(2), rows[3] as DateTimeOffset?));
        }
        return (down, orders.Select(o => o with
        {
            Invoices = o.Outbox.Count(x => x.Type == "billing.invoice-created"),
            Receipts = o.Outbox.Count(x => x.Type == "billing.send-invoice-receipt" && x.Dispatched.HasValue),
            Command = o.Outbox.SingleOrDefault(x => x.Type == "inventory.reserve")?.Id
        }).ToList());
    }
}
