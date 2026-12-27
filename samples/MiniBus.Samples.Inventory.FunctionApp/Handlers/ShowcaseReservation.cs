using Microsoft.Data.SqlClient;

namespace MiniBus.Samples.Inventory.FunctionApp.Handlers;

public sealed class ShowcaseReservation
{
    private readonly string _sql;

    public ShowcaseReservation(string sql)
    {
        var settings = new SqlConnectionStringBuilder(sql);
        if (!System.Text.RegularExpressions.Regex.IsMatch(settings.DataSource, @"^(localhost|127\.0\.0\.1),[0-9]+$")
            || settings.FailoverPartner.Length > 0 || settings.InitialCatalog != "master")
        {
            throw new InvalidOperationException("Only local session SQL is supported.");
        }
        _sql = sql;
    }

    // Each failed attempt must survive the exception passed to MiniBus recoverability.
    public async Task<bool> RecordAsync(string invoice, string messageId, string originalId, CancellationToken token)
    {
        await using var connection = new SqlConnection(_sql);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            DECLARE @down bit = (SELECT Outage FROM dbo.ShowcaseSettings WITH (HOLDLOCK));
            IF @down = 1 OR NOT EXISTS
                (SELECT 1 FROM dbo.ShowcaseAttempts WITH (UPDLOCK,HOLDLOCK) WHERE Invoice=@invoice AND Failed=0)
                INSERT dbo.ShowcaseAttempts(Invoice,MessageId,OriginalId,Failed) VALUES(@invoice,@message,@original,@down);
            ELSE SET @down = NULL;
            COMMIT;
            SELECT @down;
            """;
        command.Parameters.AddWithValue("@invoice", invoice);
        command.Parameters.AddWithValue("@message", messageId);
        command.Parameters.AddWithValue("@original", originalId);
        var result = await command.ExecuteScalarAsync(token);
        if (result is true)
        {
            throw new InvalidOperationException("Inventory unavailable (showcase outage).");
        }
        return result is false;
    }
}
