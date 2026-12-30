using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Azure;
using MiniBus.Tooling.Cli;
using MiniBus.Tooling.Core;
using Xunit;

namespace MiniBus.Tooling.Cli.Tests;

public sealed class MiniBusBrokerCliTests
{
    [Fact]
    public async Task Inventory_ReportsPartialResultsAndBoundsHealth()
    {
        var reader = new Reader { Entities = new BrokerInventoryPage([new("Orders")], true) };
        var result = await Run("broker queues --format json", reader);
        Assert.Contains("truncated", result.Error);
        Assert.Single(JsonDocument.Parse(result.Output).RootElement.EnumerateArray());
        var health = await MiniBusHealth.ReadAsync(_ => Task.FromResult<SqlHealth?>(null), () => reader, null);
        Assert.True(health.Broker!.IsTruncated);

        var large = new Reader { Entities = Enumerable.Range(1, 100).Select(i => new MiniBusBrokerEntity($"q{i}")).ToArray() };
        health = await MiniBusHealth.ReadAsync(_ => Task.FromResult<SqlHealth?>(null), () => large, null);
        Assert.True(health.Broker!.IsTruncated);
        Assert.Equal(500, health.Broker.Entities.Count);
        Assert.Equal("q4", large.Destination);
    }

    [Fact]
    public async Task Health_PreservesSourceTimeZeroAndMissingCountsWhenSqlFails()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, """
                {"observedUtc":"2026-01-02T03:04:05Z","isStale":false,"endpoints":[
                  {"endpointName":"Billing","failures":2,"failedMessageId":"invoice","retries":0,"body":"private"}]}
                """);
            var reader = new Reader { Entities = [new("Orders", ActiveMessageCount: 0)] };
            var result = await Run("health --format json", reader, key => key switch
            {
                "MINIBUS_TOOLING_PROCESSING_FILE" => path,
                MiniBusBrokerCli.ManagementSetting => "configured",
                "MINIBUS_TOOLING_SQL_CONNECTION_STRING" => "private",
                _ => null
            });
            Assert.Equal(0, result.ExitCode);
            Assert.Empty(result.Error);
            Assert.DoesNotContain("private", result.Output);
            var health = JsonSerializer.Deserialize<MiniBusHealth>(result.Output, JsonSerializerOptions.Web)!;
            Assert.Null(health.Sql);
            Assert.Equal("Orders", reader.Destination);
            Assert.Equal(0, health.Broker!.Entities[0].ActiveMessageCount);
            Assert.Null(health.Broker.Entities[0].DeadLetterMessageCount);
            using var json = JsonDocument.Parse(result.Output);
            Assert.True(json.RootElement.GetProperty("processing").GetProperty("isStale").GetBoolean());
            Assert.Equal(DateTimeOffset.Parse("2026-01-02T03:04:05Z"), health.Processing!.ObservedUtc);
            Assert.Equal(new ProcessingEndpoint("Billing", 2, "invoice", 0, null), Assert.Single(health.Processing.Endpoints));

            await File.WriteAllTextAsync(path, """{"observedUtc":"2026-01-02T03:04:05Z","endpoints":[{"endpointName":"A","failures":1}]}""");
            var failed = await Run("health", new Reader { Failure = new Exception("private") },
                key => key == "MINIBUS_TOOLING_PROCESSING_FILE" ? path : "private");
            Assert.Equal("""{"sql":null,"broker":null,"processing":null}""", failed.Output.Trim());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Health_RejectsInvalidFormatAndPropagatesCancellation()
    {
        Assert.Equal(1, (await Run("health --format csv", new Reader())).ExitCode);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MiniBusToolingCliProgram.RunAsync(["health"], TextWriter.Null, TextWriter.Null,
                new CancellationToken(true), _ => null));
    }

    [Theory]
    [InlineData("broker queues", MiniBusBrokerCli.ManagementSetting, "queues")]
    [InlineData("broker topics", MiniBusBrokerCli.ManagementSetting, "topics")]
    [InlineData("broker subscriptions --topic Orders", MiniBusBrokerCli.ManagementSetting, "Orders")]
    [InlineData("broker dlq group --queue billing", MiniBusBrokerCli.PeekSetting, "billing")]
    [InlineData("broker dlq peek --queue billing", MiniBusBrokerCli.PeekSetting, "billing")]
    public async Task Run_UsesOnlySettingsAndReaderForRequestedOperation(string args, string setting, string destination)
    {
        var reader = new Reader();
        var settings = new List<string>();

        var result = await Run(args, reader, key =>
        {
            settings.Add(key);
            return key == setting ? "configured" : null;
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(setting, Assert.Single(settings));
        Assert.Equal(destination, reader.Destination);
        Assert.Equal("", result.Error);
    }

    [Theory]
    [InlineData("broker queues", MiniBusBrokerCli.ManagementSetting)]
    [InlineData("broker topics", MiniBusBrokerCli.ManagementSetting)]
    [InlineData("broker subscriptions --topic orders", MiniBusBrokerCli.ManagementSetting)]
    [InlineData("broker dlq peek --topic orders --subscription billing", MiniBusBrokerCli.PeekSetting)]
    [InlineData("broker dlq peek --queue billing", MiniBusBrokerCli.PeekSetting)]
    public async Task Run_MissingSettingReportsItsName(string args, string setting)
    {
        using var error = new AsyncWriter();
        var exit = await MiniBusToolingCliProgram.RunAsync(args.Split(' '), TextWriter.Null, error,
            getSetting: key => key == setting ? null : "unexpected");

        Assert.Equal(1, exit);
        Assert.Contains(setting, error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("broker dlq peek --queue billing", null, 20)]
    [InlineData("broker dlq peek --topic Orders --subscription billing --limit 1", "Orders", 1)]
    [InlineData("broker dlq peek --queue billing --limit 100", null, 100)]
    public async Task Run_PeekPassesLimitAndTarget(string args, string? topic, int limit)
    {
        var reader = new Reader();

        var result = await Run(args, reader);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(("billing", topic, limit), (reader.Destination, reader.Topic, reader.Limit));
    }

    [Theory]
    [InlineData("broker dlq peek --queue billing --topic orders --subscription billing")]
    [InlineData("broker dlq peek --topic orders")]
    [InlineData("broker dlq peek --subscription billing")]
    [InlineData("broker dlq peek --queue billing --limit 0")]
    [InlineData("broker dlq peek --queue billing --limit 101")]
    [InlineData("broker dlq peek --queue billing --limit")]
    [InlineData("broker dlq peek --queue billing --queue inventory")]
    [InlineData("broker dlq group --queue billing --limit 101")]
    [InlineData("broker dlq group --topic orders")]
    [InlineData("broker dlq group --queue billing --trace-base http://viewer")]
    [InlineData("broker dlq group --queue billing --trace-base https://user@viewer")]
    [InlineData("broker dlq group --queue billing --trace-base https://viewer/?secret")]
    [InlineData("broker dlq peek --queue billing --trace-base https://viewer")]
    [InlineData("broker subscriptions")]
    public async Task Run_InvalidArgumentsDoNotReadConfigurationOrCallProvider(string args)
    {
        var reader = new Reader();

        var result = await Run(args, reader, _ => throw new InvalidOperationException("Unexpected settings read."));

        Assert.Equal(1, result.ExitCode);
        Assert.NotEmpty(result.Error);
        Assert.Null(reader.Destination);
    }

    [Fact]
    public async Task Run_ReportsZeroAndUnavailableCountsInBothFormats()
    {
        var reader = new Reader { Entities = [new("billing", ActiveMessageCount: 0)] };

        var table = await Run("broker queues", reader);
        var json = await Run("broker queues --format json", reader);

        Assert.Contains("billing | 0 | Unavailable", table.Output, StringComparison.Ordinal);
        Assert.Contains("\"activeMessageCount\": 0", json.Output, StringComparison.Ordinal);
        Assert.Contains("\"deadLetterMessageCount\": null", json.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_GroupsOnlyBoundedSubscriptionSample()
    {
        const string trace = "1234567890abcdef1234567890abcdef";
        var first = new MiniBusDeadLetterMessage("private", "private", DateTimeOffset.UnixEpoch, 1, "Order")
        {
            Category = DeadLetterCategory.RetriesExhausted, DeliveryCount = 5, TraceId = trace
        };
        var reader = new Reader
        {
            Messages =
            [
                first,
                first with { SequenceNumber = 2, DeliveryCount = 2, TraceId = null },
                first with { SequenceNumber = 3, DeliveryCount = null, TraceId = null },
                first with { SequenceNumber = 4, EnqueuedUtc = first.EnqueuedUtc.AddHours(1), TraceId = null },
                first with { SequenceNumber = 5, MessageIdentity = "Invoice" },
                new("private", null, default, 6, "Order") { TraceId = "private" },
                first with { MessageIdentity = "outside" }
            ]
        };
        const string args = "broker dlq group --topic Orders --subscription billing --limit 6 --trace-base https://viewer/trace/";
        var result = await Run(args + " --format json", reader);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(("billing", "Orders", 6), (reader.Destination, reader.Topic, reader.Limit));
        Assert.DoesNotContain("private", result.Output);
        Assert.DoesNotContain("outside", result.Output);
        using var document = JsonDocument.Parse(result.Output);
        var report = document.RootElement;
        Assert.Equal("Orders/subscriptions/billing", report.GetProperty("endpoint").GetString());
        Assert.True(report.GetProperty("isSample").GetBoolean());
        Assert.Equal(6, report.GetProperty("sampleCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, report.GetProperty("totalCount").ValueKind);
        Assert.NotEqual(default, report.GetProperty("observedUtc").GetDateTimeOffset());
        var groups = report.GetProperty("groups");
        Assert.Equal(3, groups.GetArrayLength());
        var group = groups[0];
        Assert.Equal(4, group.GetProperty("count").GetInt32());
        Assert.Equal(0, group.GetProperty("missingEnqueueCount").GetInt32());
        Assert.Equal(1, groups[2].GetProperty("missingEnqueueCount").GetInt32());
        Assert.Equal("RetriesExhausted", group.GetProperty("reason").GetString());
        Assert.Equal(first.EnqueuedUtc, group.GetProperty("firstEnqueuedUtc").GetDateTimeOffset());
        Assert.Equal(first.EnqueuedUtc.AddHours(1), group.GetProperty("lastEnqueuedUtc").GetDateTimeOffset());
        Assert.Equal(new[] { 3, 1 }, group.GetProperty("enqueuedByHourUtc").EnumerateObject().Select(h => h.Value.GetInt32()));
        Assert.Equal(2, group.GetProperty("minDeliveryCount").GetInt32());
        Assert.Equal(5, group.GetProperty("maxDeliveryCount").GetInt32());
        Assert.Equal(3, group.GetProperty("knownDeliveryCounts").GetInt32());
        Assert.Equal(3, group.GetProperty("samples").GetArrayLength());
        Assert.Equal($"https://viewer/trace/{trace}", group.GetProperty("samples")[0].GetProperty("traceLink").GetString());
        Assert.Equal("Unknown", groups[2].GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, groups[2].GetProperty("firstEnqueuedUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, groups[2].GetProperty("maxDeliveryCount").ValueKind);

        var table = await Run(args, reader);
        Assert.Contains("Sample 6 (limit 6) | Total unknown", table.Output);
        Assert.Contains("RetriesExhausted | Order | 4", table.Output);
        Assert.Contains("Enqueued 1970-01-01 00:00 UTC | 3", table.Output);
        Assert.Contains($"Sequence 1 | Deliveries 5 | Trace https://viewer/trace/{trace}", table.Output);
        Assert.Contains("#troubleshoot-dead-letters", table.Output);
        Assert.DoesNotContain("private", table.Output);
    }

    [Fact]
    public async Task Run_ReportsMissingEnqueueTimesWithinAnUntypedGroup()
    {
        const string args = "broker dlq group --queue billing";
        var reader = new Reader
        {
            Messages = [new("a", null, DateTimeOffset.UnixEpoch, 1, null), new("b", null, default, 2, null)]
        };

        var json = await Run(args + " --format json", reader);
        Assert.Equal(0, json.ExitCode);
        using var document = JsonDocument.Parse(json.Output);
        var group = Assert.Single(document.RootElement.GetProperty("groups").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, group.GetProperty("messageType").ValueKind);
        Assert.Equal(2, group.GetProperty("count").GetInt32());
        Assert.Equal(1, Assert.Single(group.GetProperty("enqueuedByHourUtc").EnumerateObject()).Value.GetInt32());
        Assert.Equal(1, group.GetProperty("missingEnqueueCount").GetInt32());

        var table = await Run(args, reader);
        Assert.Contains("Unknown | Unknown | 2", table.Output);
        Assert.Contains("Missing enqueue times | 1", table.Output);
    }

    [Fact]
    public async Task Run_DistinguishesEmptySampleFromUnavailableBroker()
    {
        const string args = "broker dlq group --queue billing";
        var empty = await Run(args, new Reader());
        Assert.Contains("Sample 0 (limit 20) | Total unknown", empty.Output);
        var json = await Run(args + " --format json", new Reader());
        Assert.Equal(0, json.ExitCode);
        using var document = JsonDocument.Parse(json.Output);
        var report = document.RootElement;
        Assert.True(report.GetProperty("isSample").GetBoolean());
        Assert.Equal(0, report.GetProperty("sampleCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, report.GetProperty("totalCount").ValueKind);
        Assert.Empty(report.GetProperty("groups").EnumerateArray());

        var failed = await Run(args, new Reader { Failure = new RequestFailedException(403, "private") });
        Assert.Equal(1, failed.ExitCode);
        Assert.Empty(failed.Output);
        Assert.Contains("denied", failed.Error);
        Assert.DoesNotContain("private", failed.Error);
    }

    [Fact]
    public async Task Run_EmptyPeekIsSuccessfulInBothFormats()
    {
        var table = await Run("broker dlq peek --queue billing", new Reader());
        var json = await Run("broker dlq peek --queue billing --format json", new Reader());

        Assert.Equal(0, table.ExitCode);
        Assert.Contains("No results.", table.Output, StringComparison.Ordinal);
        Assert.Equal(0, json.ExitCode);
        Assert.Equal("[]", json.Output.Trim());
    }

    [Fact]
    public async Task Run_PeekRendersMetadataInBothFormats()
    {
        var reader = new Reader { Messages = [new("m1", "c1", DateTimeOffset.UnixEpoch, 42, "order.received")] };

        var table = await Run("broker dlq peek --queue billing", reader);
        var json = await Run("broker dlq peek --queue billing --format json", reader);

        Assert.Contains("m1 | c1 | 1970-01-01", table.Output, StringComparison.Ordinal);
        using var document = System.Text.Json.JsonDocument.Parse(json.Output);
        var properties = document.RootElement[0].EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(new[] { "messageId", "correlationId", "enqueuedUtc", "sequenceNumber", "messageIdentity" }, properties);
    }

    [Fact]
    public async Task Run_PeekEscapesTerminalControlCharacters()
    {
        var reader = new Reader { Messages = [new("m\u001b[2J", "c\u0007", DateTimeOffset.UnixEpoch, 42, null)] };
        var result = await Run("broker dlq peek --queue billing", reader);
        Assert.Contains("m\\u001b[2J", result.Output, StringComparison.Ordinal);
        Assert.Contains("c\\u0007", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(403, "denied")]
    [InlineData(404, "not found")]
    [InlineData(501, "unavailable")]
    [InlineData(503, "Could not reach")]
    public async Task Run_BrokerFailuresReturnSanitizedDiagnostics(int status, string expected)
    {
        var reader = new Reader { Failure = new RequestFailedException(status, "SharedAccessKey=private-key") };

        var result = await Run("broker queues --format json", reader);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains(expected, result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("private-key", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_PublicEntryPointRoutesBrokerBeforeSql()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await MiniBusToolingCliProgram.RunAsync(
            ["broker", "dlq", "peek", "--queue", "billing", "--limit", "0"], output, error);

        Assert.Equal(1, exitCode);
        Assert.Contains("--limit", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(502, "Could not reach")]
    [InlineData(503, "Could not reach")]
    [InlineData(504, "Could not reach")]
    [InlineData(404, "not found")]
    [InlineData(403, "denied")]
    [InlineData(501, "unavailable")]
    [InlineData(0, "busy")]
    public async Task Run_ClassifiesSdkFailuresWithoutLeakingDetails(int status, string expected)
    {
        var failure = status == 0
            ? new ServiceBusException("private", ServiceBusFailureReason.ServiceBusy)
            : new ServiceBusException(true, "private", innerException: new RequestFailedException(status, "private"));

        var result = await Run("broker queues", new Reader { Failure = failure });

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains(expected, result.Error);
        Assert.DoesNotContain("private", result.Error);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("table")]
    public async Task Run_EnforcesLimitEvenWhenReaderReturnsExtraMessages(string format)
    {
        var reader = new Reader { Messages = [new("first", null, default, 1, null), new("second", null, default, 2, null)] };
        var result = await Run($"broker dlq peek --queue billing --limit 1 --format {format}", reader);

        Assert.Contains("first", result.Output);
        Assert.DoesNotContain("second", result.Output);
    }

    private sealed class AsyncWriter : StringWriter
    {
        public override void WriteLine(string? value) => throw new InvalidOperationException("Synchronous write");

        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            GetStringBuilder().AppendLine(buffer.ToString());
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> Run(
        string args, Reader reader, Func<string, string?>? settings = null)
    {
        using var output = new AsyncWriter();
        using var error = new AsyncWriter();
        var exitCode = await MiniBusToolingCliProgram.RunAsync(
            args.Split(' '), output, error, default,
            settings ?? (_ => "configured"), _ => reader, _ => reader);
        return (exitCode, output.ToString(), error.ToString());
    }

    private sealed class Reader : IMiniBusBrokerInventoryReader, IMiniBusDeadLetterReader
    {
        public string? Destination { get; private set; }
        public string? Topic { get; private set; }
        public int Limit { get; private set; }
        public Exception? Failure { get; init; }
        public IReadOnlyList<MiniBusBrokerEntity> Entities { get; init; } = [];
        public IReadOnlyList<MiniBusDeadLetterMessage> Messages { get; init; } = [];

        public Task<IReadOnlyList<MiniBusBrokerEntity>> ListQueuesAsync(CancellationToken cancellationToken = default) =>
            List("queues");

        public Task<IReadOnlyList<MiniBusBrokerEntity>> ListTopicsAsync(CancellationToken cancellationToken = default) =>
            List("topics");

        public Task<IReadOnlyList<MiniBusBrokerEntity>> ListSubscriptionsAsync(
            string topic, CancellationToken cancellationToken = default) => List(topic);

        public Task<IReadOnlyList<MiniBusDeadLetterMessage>> PeekAsync(
            string entityName, string? topic, int limit, CancellationToken cancellationToken = default)
        {
            Destination = entityName;
            Topic = topic;
            Limit = limit;
            return Failure is null ? Task.FromResult(Messages) : Task.FromException<IReadOnlyList<MiniBusDeadLetterMessage>>(Failure);
        }

        private Task<IReadOnlyList<MiniBusBrokerEntity>> List(string destination)
        {
            Destination = destination;
            return Failure is null ? Task.FromResult(Entities) : Task.FromException<IReadOnlyList<MiniBusBrokerEntity>>(Failure);
        }
    }
}
