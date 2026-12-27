using System.Text.Json;
using Azure.Messaging.ServiceBus;
using MiniBus.Samples.Inventory.FunctionApp.Handlers;
using MiniBus.Tooling.Core;

// Exercise failure states on an otherwise empty, disposable showcase database.
// Use synthetic deliveries and an isolated journal so these checks cannot send.
static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Unexpected showcase evidence.");
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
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
Check((await store.Read(token)).Orders.Count == 0);
await store.Execute("""
    INSERT dbo.ShowcaseOrders (Invoice,MessageId) VALUES ('sample','seed');
    UPDATE dbo.ShowcaseSettings SET Outage=1;
    """, token);
try
{
    await inventory.RecordAsync("sample", "reserve", "reserve", token);
    Check(false);
}
catch (InvalidOperationException failure) when (failure.Message.Contains("outage")) { }
await store.Execute("UPDATE dbo.ShowcaseSettings SET Outage=0", token);
Check(await inventory.RecordAsync("sample", "replacement", "reserve", token));
Check(!await inventory.RecordAsync("sample", "replacement", "reserve", token));
var order = (await store.Read(token)).Orders.Single();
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
    var checks = new Workflow(store, queue, guard, journal.FullName, "", 0);
    foreach (var expired in new[] { true, false })
    {
        guard.Expiry = DateTimeOffset.UtcNow.AddMinutes(expired ? -1 : 5);
        var result = await checks.Act(new("preview", order.Number, null, null, false), token);
        var nonce = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value).GetProperty("preview").GetString();
        if (!expired) queue.Sequence = 43;
        var refused = await checks.Act(new("confirm", order.Number, nonce, "test", true), token);
        Check(((IStatusCodeHttpResult)refused).StatusCode == (expired ? 400 : 409));
        Check((await store.Read(token)).Orders.Single().Recovery is null);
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
        var workflow = new Workflow(new Store(sql), new ProbeQueue(), new NoRecovery(), journal.FullName, "", 0);
        var reloaded = (await workflow.Snapshot(token)).Orders.Single();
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
