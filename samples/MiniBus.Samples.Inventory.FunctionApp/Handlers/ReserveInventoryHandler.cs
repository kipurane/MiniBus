using Microsoft.Extensions.Logging;
using MiniBus.Core.Context;
using MiniBus.Core.Handlers;
using MiniBus.Core.Recoverability;
using MiniBus.Samples.Contracts.Inventory;

namespace MiniBus.Samples.Inventory.FunctionApp.Handlers;

public sealed partial class ReserveInventoryHandler : IHandleMessages<ReserveInventory>
{
    private readonly InventoryReservationLog _reservations;
    private readonly ILogger<ReserveInventoryHandler> _logger;

    private readonly SqlInventoryReservations? _sql;
    private readonly ShowcaseReservation? _showcase;

    public ReserveInventoryHandler(
        InventoryReservationLog reservations,
        ILogger<ReserveInventoryHandler> logger,
        ShowcaseReservation? showcase = null,
        SqlInventoryReservations? sql = null)
    {
        _reservations = reservations;
        _logger = logger;
        _showcase = showcase;
        _sql = sql;
    }

    public async Task Handle(
        ReserveInventory message,
        MiniBusContext context,
        CancellationToken cancellationToken)
    {
        if (_showcase is not null && !await _showcase.RecordAsync(message.InvoiceId, context.MessageId,
            MiniBusOriginalMessageId.Resolve(context.Headers, context.MessageId) ?? context.MessageId, cancellationToken))
        {
            return;
        }

        var reservation = new InventoryReservation(
            message.InvoiceId,
            message.CustomerId,
            message.Sku,
            message.Quantity);
        if (_sql is null)
        {
            _reservations.Record(reservation);
        }
        else if (!await _sql.TryReserveAsync(reservation, cancellationToken))
        {
            return;
        }

        LogReserved(
            _logger,
            message.Quantity,
            message.Sku,
            message.InvoiceId,
            message.CustomerId,
            context.CorrelationId);
    }

    [LoggerMessage(
        EventId = 0,
        Level = LogLevel.Information,
        Message = "Reserved {Quantity} of {Sku} for invoice {InvoiceId}, customer {CustomerId}, correlation {CorrelationId}.")]
    private static partial void LogReserved(
        ILogger logger,
        int quantity,
        string sku,
        string invoiceId,
        string customerId,
        string correlationId);
}
