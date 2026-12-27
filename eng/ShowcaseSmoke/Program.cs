using System.Text.Json;
using Azure.Messaging.ServiceBus;
using MiniBus.Samples.Inventory.FunctionApp.Handlers;
using MiniBus.Tooling.Core;

// Exercise failure states on an otherwise empty, disposable showcase database.
// Placement uses the live session dispatcher. Inventory recovery uses synthetic deliveries.
static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Unexpected showcase evidence.");
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
var token = timeout.Token;
var sql = Environment.GetEnvironmentVariable("ShowcaseSql")!;
try
{
    _ = new ShowcaseReservation("Server=external.example,1433;Database=master");
    Check(false);
}
catch (InvalidOperationException failure) when (failure.Message.Contains("local session")) { }
var inventory = new ShowcaseReservation(sql);
var store = new Store(sql);
if (args is ["--hold"])
{
    Check((await store.Read(token)).Orders.Count == 0);
    await HoldSubmission(sql, token);
    return;
}
Check(args is ["--resume"]);
await ResumeSubmission(sql, token);
await store.Execute("""
    INSERT dbo.ShowcaseOrders (Invoice,MessageId) VALUES ('sample','seed');
    UPDATE dbo.ShowcaseSettings SET Outage=1;
    """, token);
var missing = (await store.Read(token)).Orders;
Check(missing.First() is { Submission: "Unknown", Done: false });
var refusedPlacement = await CreateWorkflow(sql).Act(new("place", missing.First().Number, null, null, false), token);
Check(refusedPlacement is IStatusCodeHttpResult { StatusCode: 409 });
Check((await store.Read(token)).Orders.Count == missing.Count);
try
{
    await inventory.RecordAsync("sample", "reserve", "reserve", token);
    Check(false);
}
catch (InvalidOperationException failure) when (failure.Message.Contains("outage")) { }
await store.Execute("UPDATE dbo.ShowcaseSettings SET Outage=0", token);
Check(await inventory.RecordAsync("sample", "replacement", "reserve", token));
Check(!await inventory.RecordAsync("sample", "replacement", "reserve", token));
var order = (await store.Read(token)).Orders.First();
Check(order.Attempts.Count == 2 && order.Reservations == 1);

var journal = Directory.CreateTempSubdirectory();
try
{
    // A changed or expired delivery must be rejected before the host records an intent.
    await store.Execute("""
        INSERT MiniBus.Inbox(EndpointName,MessageId,ProcessedUtc,HeadersJson)
            VALUES('Billing','seed',SYSUTCDATETIME(),'{}');
        INSERT MiniBus.Outbox(Id,OutgoingMessageId,EndpointName,IncomingMessageId,OperationKind,
            MessageType,Body,HeadersJson,CreatedUtc,DispatchedUtc)
            SELECT NEWID(),id,'Billing','seed','Send',kind,0x01,'{}',SYSUTCDATETIME(),SYSUTCDATETIME()
            FROM (VALUES('created','billing.invoice-created'),('receipt','billing.send-invoice-receipt'),
                        ('reserve','inventory.reserve')) v(id,kind);
        """, token);
    var queue = new ProbeQueue { Sequence = 42 };
    var guard = new NoRecovery();
    var checks = new Workflow(store, queue, guard, journal.FullName, 0);
    foreach (var expired in new[] { true, false })
    {
        guard.Expiry = DateTimeOffset.UtcNow.AddMinutes(expired ? -1 : 5);
        var result = await checks.Act(new("preview", order.Number, null, null, false), token);
        var nonce = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value).GetProperty("preview").GetString();
        if (!expired) queue.Sequence = 43;
        var refused = await checks.Act(new("confirm", order.Number, nonce, "test", true), token);
        Check(((IStatusCodeHttpResult)refused).StatusCode == (expired ? 400 : 409));
        Check((await store.Read(token)).Orders.First().Recovery is null);
    }

    await store.Execute("""
        UPDATE dbo.ShowcaseOrders SET Recovery='replacement', Delivery=42 WHERE Invoice='sample'
        """, token);
    foreach (var (stage, sent, settled) in new[]
    {
        ("SendUnknown", false, false), ("Sent", true, false),
        ("CompletionUnknown", true, false), ("Completed", true, true)
    })
    {
        await File.AppendAllTextAsync(Path.Combine(journal.FullName, "replacement.jsonl"),
            System.Text.Json.JsonSerializer.Serialize(new { Stage = stage }) + "\n", token);
        // Recreate all readers from persisted state, without the prior preview or session.
        var workflow = new Workflow(new Store(sql), new ProbeQueue(), new NoRecovery(), journal.FullName, 0);
        var reloaded = (await workflow.Snapshot(token)).Orders.First();
        Check(reloaded.Sent == sent && reloaded.Settled == settled && reloaded.Done == settled);
        Check(!(reloaded with { Receipts = 2 }).Done);
        Check(!(reloaded with { Command = "other" }).Done);
    }
}
finally
{
    journal.Delete(true);
}
Console.WriteLine("Repeated reservation and recovery evidence across restarts passed.");

static Workflow CreateWorkflow(string sql) => new(new Store(sql), new ProbeQueue(), new NoRecovery(), "", 0);

static async Task HoldSubmission(string sql, CancellationToken token)
{
    var store = new Store(sql);
    var place = new ActionRequest("place", 0, null, null, false);
    await store.Execute("""
        CREATE TRIGGER dbo.FailPlacement ON dbo.ShowcaseOrders AFTER INSERT AS
        THROW 51000, 'Simulate failure after staging send', 1;
        """, token);
    try
    {
        await CreateWorkflow(sql).Act(place, token);
        Check(false);
    }
    catch (Microsoft.Data.SqlClient.SqlException failure) when (failure.Number == 51000) { }
    await store.Execute("""
        DROP TRIGGER dbo.FailPlacement;
        IF EXISTS (SELECT 1 FROM MiniBus.Outbox WHERE EndpointName='Showcase')
            THROW 51001, 'Orphaned producer operation', 1;
        """, token);
    Check((await store.Read(token)).Orders.Count == 0);

    // Hold the send inside the placement transaction before the timer can claim it.
    await store.Execute("""
        CREATE TRIGGER dbo.HoldPlacement ON dbo.ShowcaseOrders AFTER INSERT AS
        UPDATE o SET ClaimedUtc=SYSUTCDATETIME() FROM MiniBus.Outbox o
        JOIN inserted i ON i.MessageId=o.OutgoingMessageId;
        """, token);
    Check(await CreateWorkflow(sql).Act(place, token) is IStatusCodeHttpResult { StatusCode: 200 });
    await store.Execute("DROP TRIGGER dbo.HoldPlacement", token);
    var unavailable = new Workflow(store, new OfflineQueue(), new NoRecovery(), "", 0);
    var snapshot = await unavailable.Snapshot(token);
    Check(!snapshot.QueueAvailable && !snapshot.Empty && snapshot.Orders.Single().Submission == "Queued");
    var blocked = await unavailable.Act(new("interrupt", snapshot.Orders.Single().Number, null, null, false), token);
    Check(blocked is IStatusCodeHttpResult { StatusCode: 409 });
    Check(!(await store.Read(token)).Down);
}

static async Task ResumeSubmission(string sql, CancellationToken token)
{
    var store = new Store(sql);
    var place = new ActionRequest("place", 0, null, null, false);
    var restarted = CreateWorkflow(sql);
    var queued = (await restarted.Snapshot(token)).Orders.Single();
    Check(queued is { Submission: "Queued", Received: false, Outbox.Count: 0, Done: false });
    Check(await restarted.Act(place, token) is IStatusCodeHttpResult { StatusCode: 409 });
    Check(!await store.Place(0, token));
    var next = place with { Number = queued.Number };
    await store.Execute("""
        UPDATE MiniBus.Outbox SET QuarantinedUtc=SYSUTCDATETIME(), ClaimedUtc=NULL WHERE EndpointName='Showcase'
        """, token);
    Check((await restarted.Snapshot(token)).Orders.Single().Submission == "Quarantined");
    Check(await restarted.Act(next, token) is IStatusCodeHttpResult { StatusCode: 409 });
    // Lose the first dispatch acknowledgement at the SQL write, after the real broker send.
    await store.Execute("""
        ALTER TABLE MiniBus.Outbox ADD CONSTRAINT LoseAcknowledgement
            CHECK (EndpointName <> 'Showcase' OR DispatchedUtc IS NULL);
        UPDATE MiniBus.Outbox SET QuarantinedUtc=NULL WHERE EndpointName='Showcase';
        """, token);

    async Task<Order> WaitForDelivery(int previousNumber, string submission)
    {
        while (true)
        {
            var current = (await store.Read(token)).Orders.First();
            if (current.Number > previousNumber && current.Done && current.Submission == submission)
                return current;
            await Task.Delay(250, token);
        }
    }

    var first = await WaitForDelivery(0, "Retry pending");
    Check(first.MessageId == queued.MessageId && first.Invoices == 1 && first.Reservations == 1);
    var retry = (await CreateWorkflow(sql).Snapshot(token)).Orders.Single();
    Check(retry is { Submission: "Retry pending", Received: true, Done: true });
    await store.Execute("""
        ALTER TABLE MiniBus.Outbox DROP CONSTRAINT LoseAcknowledgement;
        UPDATE MiniBus.Outbox SET NextAttemptUtc=SYSUTCDATETIME() WHERE EndpointName='Showcase';
        """, token);
    var replay = await WaitForDelivery(0, "Acknowledged");
    Check(replay.MessageId == first.MessageId && replay.Invoice == first.Invoice);
    Check(await restarted.Act(next, token) is IStatusCodeHttpResult { StatusCode: 200 });
    await WaitForDelivery(first.Number, "Acknowledged");
    var orders = (await store.Read(token)).Orders;
    Check(orders.Count == 2 && orders[1] is { Invoices: 1, Reservations: 1, Receipts: 1 });
    Check(orders[1].Command == first.Command && orders[0].Invoice != first.Invoice);
    await store.Execute("""
        IF (SELECT COUNT(*) FROM MiniBus.Outbox WHERE EndpointName='Billing'
            AND MessageType='billing.invoice-created' AND CorrelationId=@invoice) <> 1
            THROW 51002, 'Unexpected invoice count across delivery identities', 1;
        """, token, ("@invoice", first.Invoice));
    Console.WriteLine("Placement rollback, restart, replay and continued ordering passed.");
}

sealed class OfflineQueue : ServiceBusReceiver
{
    public override Task<ServiceBusReceivedMessage> PeekMessageAsync(long? fromSequenceNumber = null,
        CancellationToken cancellationToken = default) =>
        throw new ServiceBusException("Offline", ServiceBusFailureReason.ServiceCommunicationProblem);
}

sealed class ProbeQueue : ServiceBusReceiver
{
    public long? Sequence { get; set; }

    public override Task<ServiceBusReceivedMessage> PeekMessageAsync(long? fromSequenceNumber = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<ServiceBusReceivedMessage>(Sequence is long number
            ? ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "reserve", sequenceNumber: number,
                enqueuedTime: DateTimeOffset.UnixEpoch)
            : null!);
}

sealed class NoRecovery : IMiniBusDeadLetterRecovery
{
    public DateTimeOffset Expiry { get; set; }
    public Task<DeadLetterPreview?> PreviewAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<DeadLetterPreview?>(new("localhost", "inventory-queue", null, 42,
            DateTimeOffset.UnixEpoch, "inventory-queue", "replacement", Expiry));

    public Task ResubmitAsync(DeadLetterPreview preview, string reason, bool confirmed,
        CancellationToken cancellationToken = default) => throw new InvalidOperationException("Unexpected replay.");
}
