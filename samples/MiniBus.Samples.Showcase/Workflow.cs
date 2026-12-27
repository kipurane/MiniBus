using System.Text.Json;
using Azure.Messaging.ServiceBus;
using MiniBus.Tooling.Core;

internal sealed record Snapshot(bool Down, List<Order> Orders, int Tooling, bool Empty, bool QueueAvailable);

internal sealed class Workflow(Store store, ServiceBusReceiver receiver, IMiniBusDeadLetterRecovery recovery,
    string directory, int tooling)
{
    private DeadLetterPreview? _preview;
    private string? _nonce;

    public async Task<Snapshot> Snapshot(CancellationToken token)
    {
        var (down, orders) = await store.Read(token);
        // Every refresh must inspect the head, even after an earlier peek advanced the cursor.
        ServiceBusReceivedMessage? head;
        using var peek = CancellationTokenSource.CreateLinkedTokenSource(token);
        peek.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            head = await receiver.PeekMessageAsync(fromSequenceNumber: 0, cancellationToken: peek.Token);
        }
        catch (Exception failure) when (!token.IsCancellationRequested &&
            failure is ServiceBusException or TimeoutException or OperationCanceledException)
        {
            return new(down, orders, tooling, Empty: false, QueueAvailable: false);
        }
        if (head is not null && orders.FirstOrDefault() is { Sequence: null } current &&
            head.MessageId == current.Command && current.Attempts.Any(a => a.Failed))
        {
            await store.Execute("""
                UPDATE dbo.ShowcaseOrders SET Delivery=@sequence, Enqueued=@time WHERE Number=@number
                """, token, ("@sequence", head.SequenceNumber), ("@time", head.EnqueuedTime), ("@number", current.Number));
            orders[0] = current with { Sequence = head.SequenceNumber, Enqueued = head.EnqueuedTime };
        }

        if (head != null && orders.FirstOrDefault() is { } latest)
        {
            latest.AtHead = head.SequenceNumber == latest.Sequence && head.EnqueuedTime == latest.Enqueued
                && head.MessageId == latest.Command;
        }

        foreach (var order in orders.Where(o => o.Recovery != null))
        {
            var path = Path.Combine(directory, order.Recovery + ".jsonl");
            if (!File.Exists(path)) continue;
            var last = (await File.ReadAllLinesAsync(path, token)).LastOrDefault();
            if (last is null) continue;
            using var entry = JsonDocument.Parse(last);
            var stage = entry.RootElement.GetProperty("Stage").GetString();
            order.Sent = stage is "Sent" or "CompletionUnknown" or "Completed";
            order.Settled = stage == "Completed" && head?.SequenceNumber != order.Sequence;
        }
        return new(down, orders, tooling, head is null, QueueAvailable: true);
    }

    public async Task<IResult> Act(ActionRequest request, CancellationToken token)
    {
        var state = await Snapshot(token);
        if (!state.QueueAvailable)
            return Results.Conflict("Inventory queue unavailable. Refresh before continuing.");
        var current = state.Orders.FirstOrDefault();
        if (request.Number != (current?.Number ?? 0))
            return Results.Conflict("Order changed. Refresh first.");

        if (request.Action is "restore" or "interrupt")
        {
            if (current is { Done: false } && !(request.Action == "restore" && current.AtHead))
                return Results.Conflict("Wait for the reservation or a confirmed dead letter.");
            _preview = null;
            await store.Execute("UPDATE dbo.ShowcaseSettings SET Outage=@down", token,
                ("@down", request.Action == "interrupt"));
            return Results.Ok();
        }
        if (request.Action == "place")
        {
            if (current is { Done: false } || !state.Empty)
                return Results.Conflict("Resolve the current order first.");
            return await store.Place(request.Number, token)
                ? Results.Ok()
                : Results.Conflict("Order changed. Refresh first.");
        }
        if (state.Down || current is not { Billed: true, Sequence: not null, Recovery: null })
            return Results.Conflict("Restore Inventory and check Billing and the dead letter first.");

        if (!current.AtHead)
            return Results.Conflict("The selected delivery is no longer at the queue head.");

        if (request.Action == "preview")
        {
            _preview = await recovery.PreviewAsync(token);
            if (_preview == null || _preview.SequenceNumber != current.Sequence || _preview.EnqueuedAt != current.Enqueued)
            {
                _preview = null;
                return Results.Conflict("The queue head changed.");
            }
            _nonce = Guid.NewGuid().ToString("N");
            return Results.Ok(new { preview = _nonce, _preview.Destination, _preview.ExpiresAt });
        }
        if (request.Action != "confirm" || !request.Confirmed || request.Preview != _nonce ||
            _preview is null || _preview.SequenceNumber != current.Sequence || _preview.ExpiresAt <= DateTimeOffset.UtcNow ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 256)
            return Results.BadRequest("Preview again, supply a reason and confirm.");

        var preview = _preview;
        _preview = null;
        await store.Execute("UPDATE dbo.ShowcaseOrders SET Recovery=@key WHERE Number=@number", token,
            ("@key", preview.RecoveryId), ("@number", current.Number));
        try
        {
            await recovery.ResubmitAsync(preview, request.Reason, true, token);
        }
        catch (InvalidOperationException) when (!File.Exists(Path.Combine(directory, preview.RecoveryId + ".jsonl")))
        {
            // The provider validates the locked head before opening its mandatory send journal.
            await store.Execute("UPDATE dbo.ShowcaseOrders SET Recovery=NULL WHERE Number=@number", token,
                ("@number", current.Number));
            return Results.Conflict("The delivery or route failed validation. Inspect the queue and preview again.");
        }
        return Results.Ok();
    }
}
