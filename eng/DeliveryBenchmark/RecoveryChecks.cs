using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using Microsoft.Data.SqlClient;
using MiniBus.Core.Serialization;
using MiniBus.Persistence.Sql;

internal sealed class RecoveryChecks(string sql, ServiceBusClient client)
{
    public async Task RunAsync()
    {
        await QueryAsync("CREATE TABLE Effects (EndpointName nvarchar(200), MessageId nvarchar(200))");
        await CheckInboxAsync();
        await CheckDispatchAsync();
        await CheckSagasAsync();
    }

    private async Task CheckInboxAsync()
    {
        await using var sender = client.CreateSender(Workload.Queue);
        await sender.SendMessagesAsync([
            new ServiceBusMessage("order") { MessageId = "order" },
            new ServiceBusMessage("order") { MessageId = "order" }
        ]);
        using var first = new Worker("before");
        var a = await first.DeliveryAsync("order");
        await first.ExpectAsync("prepared");
        using var second = new Worker("after");
        var b = await second.DeliveryAsync("order");
        Require(a.Sequence != b.Sequence, "Expected distinct input deliveries");
        var timer = Stopwatch.StartNew();
        while (await QueryAsync($"""
            SELECT COUNT(*) FROM sys.dm_exec_requests
            WHERE session_id = {b.Session} AND blocking_session_id = {a.Session} AND wait_type LIKE 'LCK%'
            """) != "1")
        {
            Require(timer.Elapsed < TimeSpan.FromSeconds(15), "No overlapping inbox lock wait");
            await Task.Delay(100);
        }
        Console.WriteLine($"Inbox lock confirmed across workers {first.Id} and {second.Id}");
        first.Interrupt();
        await second.ExpectAsync("committed");
        second.Interrupt();
        await CheckEffectsAsync("Billing", "order");
        Require(await QueryAsync("SELECT COUNT(*) FROM MiniBus.Outbox") == "1", "Expected one captured send");

        var pending = new HashSet<long> { a.Sequence, b.Sequence };
        for (var i = 0; i < 2; i++)
        {
            using var retry = new Worker("redelivery");
            Require(pending.Remove((await retry.DeliveryAsync("order")).Sequence), "Unexpected redelivery");
            await retry.FinishAsync("duplicate");
        }
        await CheckEffectsAsync("Billing", "order");
        Require(await QueryAsync("SELECT COUNT(*) FROM MiniBus.Outbox") == "1", "Duplicate capture on redelivery");
        Console.WriteLine("Both redeliveries settled as duplicates after pre-commit and post-commit exits");
    }

    private async Task CheckDispatchAsync()
    {
        var id = await QueryAsync("""
            SELECT OutgoingMessageId FROM MiniBus.Outbox
            WHERE EndpointName = 'Billing' AND IncomingMessageId = 'order' AND DispatchedUtc IS NULL
            """);
        Require(id.Length > 0, "Missing pending send");
        using var paused = new Worker("pause");
        await paused.ExpectAsync("accepted " + id);
        using (var competing = new Worker("dispatch"))
            await competing.FinishAsync("0");
        paused.Interrupt();
        Require(await QueryAsync("""
            UPDATE MiniBus.Outbox SET ClaimedUtc = DATEADD(hour, -1, SYSUTCDATETIME())
            WHERE ClaimedUtc IS NOT NULL AND DispatchedUtc IS NULL AND AttemptCount = 1;
            SELECT @@ROWCOUNT
            """) == "1", "Expected one uncertain claim");
        using var first = new Worker("reclaim");
        using var second = new Worker("reclaim");
        await first.ExpectAsync("ready");
        await second.ExpectAsync("ready");
        first.Resume();
        second.Resume();
        var counts = await Task.WhenAll(first.ResultAsync(), second.ResultAsync());
        Require(counts.Order().SequenceEqual(["0", "1"]), "Expected a single successful reclaim");
        Require(await QueryAsync("""
            SELECT COUNT(*) FROM MiniBus.Outbox
            WHERE DispatchedUtc IS NOT NULL AND ClaimedUtc IS NULL AND AttemptCount = 2 AND OutgoingMessageId = @id
            """, id) == "1",
            "Replay was not marked dispatched");
        using (var drained = new Worker("dispatch"))
            await drained.FinishAsync("0");

        var sequences = new HashSet<long>();
        foreach (var outcome in new[] { "applied", "duplicate" })
        {
            using var consumer = new Worker("downstream");
            Require(sequences.Add((await consumer.DeliveryAsync(id)).Sequence), "Expected distinct sends");
            await consumer.FinishAsync(outcome);
            await CheckEffectsAsync("Inventory", id);
        }
        Require(await QueryAsync("""
            SELECT CASE WHEN COUNT(*) = 1 AND MIN(OutgoingMessageId) = @id
                AND COUNT(DispatchedUtc) = 1 AND COUNT(ClaimedUtc) = 0 THEN 1 ELSE 0 END
            FROM MiniBus.Outbox
            """, id) == "1",
            "Expected only the dispatched, unclaimed operation after settlement");
        await using var receiver = client.CreateReceiver("inventory-queue");
        Require(await receiver.PeekMessageAsync() is null, "Extra downstream delivery");
        Console.WriteLine($"Live claim excluded competitor. Replay {id} settled twice with one effect");
    }

    private async Task CheckSagasAsync()
    {
        var options = new MiniBusSqlPersistenceOptions { ConnectionFactory = () => new SqlConnection(sql) };
        var sagas = new SqlSagaPersistence(options, new SqlSagaDataSerializer(new SystemTextJsonMessageSerializer()));
        var version = "missing";
        Guid? identity = null;
        for (var count = 1; count <= 4; count++)
        {
            using var writer = new Worker("saga");
            await writer.ExpectAsync(version);
            if (count % 2 == 1)
            {
                using var rival = new Worker("saga");
                await rival.ExpectAsync(version);
                writer.Resume();
                rival.Resume();
                var outcomes = await Task.WhenAll(writer.ResultAsync(), rival.ResultAsync());
                Require(outcomes.Order().SequenceEqual(["conflict", "saved"]), "Expected one conflicting write");
            }
            else
            {
                writer.Resume();
                await writer.FinishAsync("saved");
            }
            var current = await sagas.LoadAsync<Counter>("order") ?? throw new InvalidOperationException("Missing saga");
            identity ??= current.Data.Id;
            Require(current.Data.Id == identity && current.Data.Effects == count && current.Version != version,
                "Unexpected saga effect, identity or version");
            version = current.Version;
        }
        Console.WriteLine("Saga start and update each conflicted once. Four effects on one saga after retries");
    }

    private async Task CheckEffectsAsync(string endpoint, string id)
    {
        foreach (var table in new[] { "MiniBus.Inbox", "Effects" })
        {
            Require(await QueryAsync($"""
                SELECT CASE WHEN COUNT(*) = 1 AND MIN(MessageId) = @id THEN 1 ELSE 0 END
                FROM {table} WHERE EndpointName = '{endpoint}'
                """, id) == "1", $"Unexpected {table} for {endpoint}");
        }
    }

    private async Task<string> QueryAsync(string query, string id = "")
    {
        await using var connection = new SqlConnection(sql);
        await connection.OpenAsync();
        await using var command = new SqlCommand(query, connection);
        command.Parameters.AddWithValue("@id", id);
        return (await command.ExecuteScalarAsync())?.ToString() ?? "";
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class Worker(string role) : IDisposable
    {
        private readonly Process process = Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(Worker).Assembly.Location, "--worker", role },
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        }) ?? throw new InvalidOperationException("Cannot launch worker");

        public int Id => process.Id;
        public void Resume() => process.StandardInput.WriteLine("continue");

        private async Task<string> ReadAsync() =>
            await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(110))
            ?? throw new InvalidOperationException($"Worker {role} exited unexpectedly");

        public async Task<(int Session, long Sequence)> DeliveryAsync(string id)
        {
            var fields = (await ReadAsync()).Split(' ');
            Require(fields.Length == 3 && fields[2] == id, $"Wrong delivery for {role}");
            return (int.Parse(fields[0]), long.Parse(fields[1]));
        }

        public async Task ExpectAsync(string expected) =>
            Require(await ReadAsync() == expected, $"Expected {expected} from {role}");

        public async Task<string> ResultAsync()
        {
            var result = await ReadAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Require(process.ExitCode == 0, $"Worker {role} failed");
            return result;
        }

        public async Task FinishAsync(string expected) =>
            Require(await ResultAsync() == expected, $"Expected {expected} from {role}");

        public void Interrupt()
        {
            process.Kill();
            Require(process.WaitForExit(10000) && process.ExitCode != 0, $"Failed to interrupt {role}");
        }

        public void Dispose()
        {
            using (process)
            {
                if (!process.HasExited)
                    Interrupt();
            }
        }
    }
}
