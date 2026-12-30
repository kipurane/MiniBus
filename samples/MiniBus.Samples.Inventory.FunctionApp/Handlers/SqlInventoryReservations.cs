using Microsoft.Data.SqlClient;

namespace MiniBus.Samples.Inventory.FunctionApp.Handlers;

public sealed class SqlInventoryReservations
{
    private readonly string _connectionString;
    private readonly string _table;

    public SqlInventoryReservations(string connectionString, string schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        _connectionString = new SqlConnectionStringBuilder(connectionString).ConnectionString;
        using var builder = new SqlCommandBuilder();
        _table = $"{builder.QuoteIdentifier(schema)}.[InventoryReservations]";
    }

    public async Task<bool> TryReserveAsync(InventoryReservation reservation, CancellationToken token)
    {
        Validate(reservation.InvoiceId);
        Validate(reservation.CustomerId);
        Validate(reservation.Sku);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var command = connection.CreateCommand();
        command.Transaction = (SqlTransaction)transaction;
        // Hold the key range through insertion even when both workers find an empty table.
        command.CommandText = $"""
            SELECT CustomerId, Sku, Quantity
            FROM {_table} WITH (UPDLOCK, HOLDLOCK)
            WHERE InvoiceKey = CONVERT(varbinary(400), @invoice)
              AND InvoiceByteLength = DATALENGTH(@invoice);
            """;
        command.Parameters.AddWithValue("@invoice", reservation.InvoiceId);
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            if (await reader.ReadAsync(token))
            {
                if (reader.GetString(0) != reservation.CustomerId ||
                    reader.GetString(1) != reservation.Sku ||
                    reader.GetInt32(2) != reservation.Quantity)
                {
                    throw new InvalidOperationException("Conflicting reservation for an existing invoice.");
                }

                return false;
            }
        }

        command.CommandText = $"""
            INSERT INTO {_table} (InvoiceId, CustomerId, Sku, Quantity)
            VALUES (@invoice, @customer, @sku, @quantity);
            """;
        command.Parameters.AddWithValue("@customer", reservation.CustomerId);
        command.Parameters.AddWithValue("@sku", reservation.Sku);
        command.Parameters.AddWithValue("@quantity", reservation.Quantity);
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    private static void Validate(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Length, 200);
    }
}
