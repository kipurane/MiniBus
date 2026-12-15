using System.Data.Common;
using Microsoft.Extensions.Configuration;

internal sealed class LocalPorts(IConfiguration settings)
{
    public int Sql { get; } = Read(settings, nameof(Sql), 14333);
    public int Amqp { get; } = Read(settings, nameof(Amqp), 5672);
    public int EmulatorHttp { get; } = Read(settings, nameof(EmulatorHttp), 5300);
    public int Blob { get; } = Read(settings, nameof(Blob), 10000);
    public int Queue { get; } = Read(settings, nameof(Queue), 10001);
    public int Table { get; } = Read(settings, nameof(Table), 10002);
    public int Billing { get; } = Read(settings, nameof(Billing), 7071);
    public int Inventory { get; } = Read(settings, nameof(Inventory), 7072);
    public int Dispatcher { get; } = Read(settings, nameof(Dispatcher), 7073);

    private static int Read(IConfiguration settings, string name, int fallback)
    {
        var value = settings[$"Ports:{name}"];
        if (value is null)
        {
            return fallback;
        }

        return int.TryParse(value, out var port) && port is > 0 and <= 65535
            ? port
            : throw new InvalidOperationException($"Ports:{name} must be between 1 and 65535.");
    }

    public void ConfigureConnections()
    {
        if (string.IsNullOrWhiteSpace(settings["Parameters:mssql-sa-password"]))
        {
            settings["Parameters:mssql-sa-password"] =
                "Mb1!" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        }

        var sqlSettings = new DbConnectionStringBuilder
        {
            ConnectionString = settings["Parameters:billing-sql"]
        };
        if (!sqlSettings.ContainsKey("Password") && !sqlSettings.ContainsKey("Pwd")
            && sqlSettings.TryGetValue("Server", out var server) && server.ToString() == "localhost,14333"
            && sqlSettings.TryGetValue("User Id", out var user)
            && string.Equals(user.ToString(), "sa", StringComparison.OrdinalIgnoreCase))
        {
            sqlSettings["Password"] = settings["Parameters:mssql-sa-password"];
        }

        if (Sql != 14333)
        {
            sqlSettings["Server"] = $"localhost,{Sql}";
        }
        settings["Parameters:billing-sql"] = sqlSettings.ConnectionString;

        if (Amqp != 5672)
        {
            var emulator = new DbConnectionStringBuilder
            {
                ConnectionString = settings["Parameters:servicebus-connection-string"]
            };
            emulator["Endpoint"] = $"sb://localhost:{Amqp}";
            settings["Parameters:servicebus-connection-string"] = emulator.ConnectionString;
        }

        if ((Blob, Queue, Table) != (10000, 10001, 10002))
        {
            // Azurite's public development account requires explicit endpoints on custom ports.
            settings["Parameters:functions-storage-connection-string"] =
                "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;" +
                "AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;" +
                $"BlobEndpoint=http://127.0.0.1:{Blob}/devstoreaccount1;" +
                $"QueueEndpoint=http://127.0.0.1:{Queue}/devstoreaccount1;" +
                $"TableEndpoint=http://127.0.0.1:{Table}/devstoreaccount1;";
        }
    }
}
