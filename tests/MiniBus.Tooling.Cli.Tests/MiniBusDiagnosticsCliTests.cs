using System.Text.Json;
using MiniBus.Tooling.Cli;
using MiniBus.Tooling.Core;
using Xunit;

namespace MiniBus.Tooling.Cli.Tests;

public sealed class MiniBusDiagnosticsCliTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("diagnostics test ");
    private string Logs => Path.Combine(_folder.FullName, "processing.jsonl");
    private string Export => Path.Combine(_folder.FullName, "sql.json");
    private const string Trace = "1234567890abcdef1234567890abcdef";

    [Theory]
    [InlineData("message", "root")]
    [InlineData("causation", "child")]
    [InlineData("correlation", "workflow")]
    [InlineData("trace", Trace)]
    [InlineData("saga", "order-32")]
    public async Task Run_JoinsProducerReplayAndConsumer(string by, string id)
    {
        File.WriteAllText(Logs, """
            {"Timestamp":"2026-01-01T00:05:00Z","Category":"MiniBus.Processing","State":{"EndpointName":"Inventory","MessageId":"child","ProcessingOutcome":"completed","RetryAttempt":"1","DelayedRetryAttempt":2,"SagaCorrelationId":"order-32","Body":"secret"}}
            {"Timestamp":"2026-01-01T00:01:00Z","Category":"MiniBus.Processing","State":{"EndpointName":"Billing","MessageId":"root","CorrelationId":"workflow","ProcessingOutcome":"completed"}}
            {"Timestamp":"2026-01-01T00:04:00Z","Category":"MiniBus.Processing","Exception":"secret","State":{"EndpointName":"Inventory","MessageId":"child","ProcessingOutcome":"retried"}}
            {"Timestamp":"2026-01-01T00:06:00Z","Category":"MiniBus.Processing","Scopes":[{"TraceId":"1234567890abcdef1234567890abcdef"}],"State":{"EndpointName":"Next","MessageId":"third","CausationId":"child","ProcessingOutcome":"completed"}}
            {"Timestamp":"2026-01-01T00:00:00Z","Category":"MiniBus.Processing","State":{"EndpointName":"Other","MessageId":"workflow","ProcessingOutcome":"failed"}}
            """);
        var time = DateTimeOffset.Parse("2026-01-01T00:02:00Z");
        var row = new MiniBusOutboxRecord(Guid.NewGuid(), "child", "Billing", "root", "Send", "Update",
            null, time, null, time.AddMinutes(1), 2, "secret", MiniBusOutboxStatus.Dispatched,
            new Dictionary<string, string>());
        using var export = new StringWriter();
        MiniBusToolingCliApplication.WriteObject(new[] { row }, export, true);
        File.WriteAllText(Export, export.ToString());

        var result = await Run(by, id, "--outbox", Export, "--trace-base", "https://traces.example/trace/");
        Assert.Equal(0, result.Code);
        foreach (var hidden in new[] { "secret", "root", "order-32", "child", "workflow", "Other" })
            Assert.DoesNotContain(hidden, result.Output);
        var document = JsonDocument.Parse(result.Output).RootElement;
        Assert.False(document.GetProperty("identifiersIncluded").GetBoolean());
        var events = document.GetProperty("events");
        Assert.Equal(new[] { "completed", "sql-created", "sql-dispatched", "retried", "completed", "completed" },
            events.EnumerateArray().Select(e => e.GetProperty("processingOutcome").GetString()));
        Assert.Equal(2, events[2].GetProperty("sqlClaimCount").GetInt32());
        Assert.Contains("Earlier SQL claims", result.Output);
        Assert.Equal(events[2].GetProperty("messageId").GetString(), events[4].GetProperty("messageId").GetString());
        Assert.Equal(1, events[4].GetProperty("retryAttempt").GetInt32());
        Assert.Equal(2, events[4].GetProperty("delayedRetryAttempt").GetInt32());
        Assert.Equal("https://traces.example/trace/" + Trace, events[5].GetProperty("traceLink").GetString());

        var visible = await Run(by, id, "--outbox", Export, "--include-identifiers");
        Assert.True(JsonDocument.Parse(visible.Output).RootElement.GetProperty("identifiersIncluded").GetBoolean());
        Assert.Contains("order-32", visible.Output);
        Assert.DoesNotContain("secret", visible.Output);
    }

    [Fact]
    public async Task Run_ReportsMissingEvidenceWithoutDumpingInvalidInput()
    {
        File.WriteAllText(Logs, """
            secret
            {"Timestamp":"2026-01-01T00:05:00Z","Category":"MiniBus.Processing","TraceId":"secret","State":{"EndpointName":"Inventory","MessageId":"child","CausationId":"parent","ProcessingOutcome":"delayed-retry-scheduled"}}
            """);
        var result = await Run("message", "child");
        Assert.Equal(0, result.Code);
        Assert.DoesNotContain("secret", result.Output);
        Assert.Contains("Invalid log records skipped: 1", result.Output);
        Assert.Contains("No matching SQL", result.Output);
        Assert.Contains("Parent processing missing", result.Output);
        Assert.Contains("Trace context missing", result.Output);
        Assert.Contains("Final processing outcome missing", result.Output);
        Assert.Contains("No matching evidence", (await Run("message", "parent")).Output);
    }

    [Fact]
    public async Task Run_DistinguishesUnconfirmedDispatchFromMissingConsumer()
    {
        File.WriteAllText(Logs, "");
        File.WriteAllText(Export, """
            [{"endpointName":"Billing","outgoingMessageId":"child","createdUtc":"2026-01-01T00:02:00Z","status":7,"attemptCount":3}]
            """);
        var pending = await Run("message", "child", "--outbox", Export);
        Assert.Contains("Quarantined", pending.Output);
        Assert.Contains("SQL dispatch unconfirmed", pending.Output);
        Assert.DoesNotContain("sql-dispatched", pending.Output);

        File.WriteAllText(Export, """
            [{"endpointName":"Billing","outgoingMessageId":"child","createdUtc":"2026-01-01T00:02:00Z","status":2,"attemptCount":1,"dispatchedUtc":"2026-01-01T00:03:00Z"}]
            """);
        var dispatched = await Run("message", "child", "--outbox", Export);
        Assert.Contains("Consumer processing missing", dispatched.Output);
        Assert.DoesNotContain("SQL dispatch unconfirmed", dispatched.Output);
    }

    [Theory]
    [InlineData("producer:00112233445566778899001122334455", false)]
    [InlineData("producer:short", true)]
    public async Task Run_DistinguishesProducerMarkerFromMissingParent(string id, bool missingParent)
    {
        File.WriteAllText(Logs, "");
        File.WriteAllText(Export, $$"""
            [{"endpointName":"Showcase","outgoingMessageId":"{{id}}","incomingMessageId":"{{id}}",
              "createdUtc":"2026-01-01T00:02:00Z","status":2,"attemptCount":1,"dispatchedUtc":"2026-01-01T00:03:00Z"}]
            """);
        var result = await Run("message", id, "--outbox", Export, "--include-identifiers");
        Assert.Equal(0, result.Code);
        Assert.Contains("Consumer processing missing", result.Output);
        Assert.Equal(missingParent, result.Output.Contains("Parent processing missing"));
        var events = JsonDocument.Parse(result.Output).RootElement.GetProperty("events");
        Assert.Equal(2, events.GetArrayLength());
        Assert.All(events.EnumerateArray(), e =>
            Assert.Equal(missingParent ? id : null, e.GetProperty("causationId").GetString()));
    }

    [Fact]
    public async Task Run_RejectsInvalidFilesAndOptions()
    {
        Assert.Equal(1, (await Run("message", "x")).Code);
        File.WriteAllText(Logs, "");
        File.WriteAllText(Export, "secret");
        Assert.Equal(1, (await Run("message", "x", "--outbox", Export)).Code);
        Assert.Equal(1, (await Run("message", "x", "--trace-base", "https://secret@example.com")).Code);
        Assert.Equal(1, (await Run("message", "x", "--include-identifiers", "false")).Code);
        Assert.Equal(1, (await Run("message", "x", "--id", "secret")).Code);
        Assert.Equal(1, (await Run("99", "x")).Code);
        using (var stream = File.OpenWrite(Logs)) stream.SetLength(4194305);
        Assert.Equal(1, (await Run("message", "x")).Code);
    }

    private async Task<(int Code, string Output)> Run(string by, string id, params string[] extra)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await MiniBusToolingCliProgram.RunAsync(
            ["diagnostics", "--logs", Logs, "--by", by, "--id", id, .. extra],
            output, error, getSetting: _ => throw new InvalidOperationException());
        Assert.DoesNotContain("secret", error.ToString());
        return (code, output.ToString());
    }

    public void Dispose() => _folder.Delete(true);
}
